"""Rebuilds Xbox 360 XACT wave banks (XMA) as little-endian MS-ADPCM banks that FAudio plays on any platform.

FAudio decodes XMA only through Windows Media Foundation or GStreamer, which a Switch homebrew build does not have, so
the banks are converted at install time, from the player's own files. Uses ffmpeg's XMA2 decoder and MS-ADPCM encoder.

Usage:
  python -I xwb_to_adpcm.py <out_dir> <bank.xwb> [<bank.xwb> ...] [--gain-db auto|<dB>] [--report report.json]

--gain-db auto (the default) measures the peak over every bank and lowers all of them by the same amount so the peak
fits 16 bits (Vampire Smile's music decodes to +2 dB over full scale). One gain for every bank keeps their balance.
"""
import argparse
import json
import math
import os
import struct
import subprocess
import tempfile

import numpy as np

TAG_PCM, TAG_XMA, TAG_ADPCM, TAG_WMA = 0, 1, 2, 3
FLAG_STREAMING = 0x1
FLAG_SEEKTABLES = 0x80000
ADPCM_PER_CHANNEL = 256           # bytes per channel per block; XACT stores it as wBlockAlign + 22 (FAudio FACT.c)
ADPCM_ALIGN_FIELD = ADPCM_PER_CHANNEL - 22
SAMPLES_PER_BLOCK = (ADPCM_PER_CHANNEL - 6) * 2   # FAudio: ((nBlockAlign / nChannels) - 6) * 2


class Bank:
    def __init__(self, path):
        self.path = path
        self.raw = open(path, 'rb').read()
        magic = self.raw[:4]
        if magic == b'DNBW':
            self.e = '>'
        elif magic == b'WBND':
            self.e = '<'
        else:
            raise ValueError(f'{path}: not a wave bank')
        e = self.e
        self.version, self.header_version = struct.unpack_from(e + 'II', self.raw, 4)
        if self.version < 42:
            raise ValueError(f'{path}: XACT version {self.version} is not handled (needs 42 or later)')
        self.segs = [struct.unpack_from(e + 'II', self.raw, 12 + i * 8) for i in range(5)]
        bd = self.segs[0][0]
        self.bankdata = bytearray(self.raw[bd:bd + self.segs[0][1]])
        self.flags, self.count = struct.unpack_from(e + 'II', self.raw, bd)
        self.name = self.raw[bd + 8:bd + 72].split(b'\0')[0].decode('ascii')
        self.entry_size, self.name_size, self.alignment, self.compact = struct.unpack_from(e + 'IIII', self.raw, bd + 72)
        self.build_time = struct.unpack_from(e + 'Q', self.raw, bd + 88)[0] if self.segs[0][1] >= 96 else 0
        if self.entry_size != 24:
            raise ValueError(f'{path}: compact or short entries ({self.entry_size} bytes) are not handled yet')
        self.entries = []
        md = self.segs[1][0]
        for i in range(self.count):
            fad, fmt, off, length, loop_start, loop_total = struct.unpack_from(e + '6I', self.raw, md + i * 24)
            self.entries.append(dict(index=i, flags=fad & 0xF, duration=fad >> 4, tag=fmt & 3,
                                     channels=(fmt >> 2) & 7, rate=(fmt >> 5) & 0x3FFFF, align=(fmt >> 23) & 0xFF,
                                     bits=fmt >> 31, offset=off, length=length,
                                     loop_start=loop_start, loop_total=loop_total))

    def wave(self, entry):
        base = self.segs[4][0]
        return self.raw[base + entry['offset']: base + entry['offset'] + entry['length']]


def xma_to_float(data, entry, tmpdir):
    """Decodes one XMA entry to float32 frames (n, channels) with ffmpeg."""
    ch, rate, dur = entry['channels'], entry['rate'], entry['duration']
    ext = struct.pack('<HIIIIIIIBBH', (ch + 1) // 2, 0 if ch == 1 else (1 << ch) - 1, dur, 2048, 0, dur, 0, 0, 0, 4,
                      max(1, len(data) // 2048))
    fmt = struct.pack('<HHIIHHH', 0x166, ch, rate, rate * ch * 2, 2048, 16, len(ext)) + ext
    body = b'WAVE' + b'fmt ' + struct.pack('<I', len(fmt)) + fmt + b'data' + struct.pack('<I', len(data)) + data
    src = os.path.join(tmpdir, 'in.wav')
    with open(src, 'wb') as f:
        f.write(b'RIFF' + struct.pack('<I', len(body)) + body)
    out = subprocess.run(['ffmpeg', '-v', 'error', '-i', src, '-f', 'f32le', '-'], check=True,
                         stdout=subprocess.PIPE).stdout
    pcm = np.frombuffer(out, dtype='<f4').reshape(-1, ch)
    if len(pcm) < dur:                     # the decoder drops the last partial frame: pad with silence
        pcm = np.vstack([pcm, np.zeros((dur - len(pcm), ch), dtype='<f4')])
    return pcm[:dur]


def raw_to_float(data, entry, e):
    ch = entry['channels']
    if entry['tag'] == TAG_PCM:
        if entry['bits']:
            return (np.frombuffer(data, dtype=e + 'i2').reshape(-1, ch) / 32768.0).astype('<f4')
        return ((np.frombuffer(data, dtype='u1').reshape(-1, ch).astype('<f4') - 128) / 128.0)
    raise ValueError(f"entry {entry['index']}: format tag {entry['tag']} is not handled")


def float_to_adpcm(pcm, rate, tmpdir):
    """Encodes float32 frames to MS-ADPCM blocks of ADPCM_PER_CHANNEL bytes per channel; returns the raw blocks."""
    ch = pcm.shape[1]
    s16 = np.clip(np.round(pcm * 32767.0), -32768, 32767).astype('<i2')
    src = os.path.join(tmpdir, 'in.s16')
    dst = os.path.join(tmpdir, 'out.wav')
    s16.tofile(src)
    subprocess.run(['ffmpeg', '-v', 'error', '-y', '-f', 's16le', '-ar', str(rate), '-ac', str(ch), '-i', src,
                    '-c:a', 'adpcm_ms', '-block_size', str(ADPCM_PER_CHANNEL * ch), dst], check=True)
    w = open(dst, 'rb').read()
    pos = 12
    while pos < len(w):
        cid, size = w[pos:pos + 4], struct.unpack_from('<I', w, pos + 4)[0]
        if cid == b'fmt ':
            tag, fch, _, _, block_align = struct.unpack_from('<HHIIH', w, pos + 8)
            if tag == 0xFFFE:                  # WAVE_FORMAT_EXTENSIBLE: the subformat GUID starts with the real tag
                tag = struct.unpack_from('<H', w, pos + 8 + 24)[0]
            assert tag == 2 and fch == ch and block_align == ADPCM_PER_CHANNEL * ch, (tag, fch, block_align)
        if cid == b'data':
            blocks = w[pos + 8: pos + 8 + size]
            n = len(blocks) // (ADPCM_PER_CHANNEL * ch)
            assert len(blocks) % (ADPCM_PER_CHANNEL * ch) == 0 and n * SAMPLES_PER_BLOCK >= len(pcm), (len(blocks), len(pcm))
            return blocks
        pos += 8 + size + (size & 1)
    raise RuntimeError('ffmpeg wrote no data chunk')


def adpcm_snr(blocks, pcm, rate, tmpdir):
    """SNR in dB of the ADPCM blocks decoded by ffmpeg against the 16-bit input."""
    ch = pcm.shape[1]
    block_align = ADPCM_PER_CHANNEL * ch
    fmt = struct.pack('<HHIIHHHHH', 2, ch, rate, rate * block_align // SAMPLES_PER_BLOCK, block_align, 4, 32,
                      SAMPLES_PER_BLOCK, 7)
    fmt += b''.join(struct.pack('<hh', *c) for c in [(256, 0), (512, -256), (0, 0), (192, 64), (240, 0),
                                                       (460, -208), (392, -232)])
    body = b'WAVE' + b'fmt ' + struct.pack('<I', len(fmt)) + fmt + b'data' + struct.pack('<I', len(blocks)) + blocks
    p = os.path.join(tmpdir, 'chk.wav')
    with open(p, 'wb') as f:
        f.write(b'RIFF' + struct.pack('<I', len(body)) + body)
    out = subprocess.run(['ffmpeg', '-v', 'error', '-i', p, '-f', 'f32le', '-'], check=True,
                         stdout=subprocess.PIPE).stdout
    dec = np.frombuffer(out, dtype='<f4').reshape(-1, ch)[:len(pcm)]
    ref = np.clip(pcm[:len(dec)], -1, 1)
    sig = float((ref ** 2).mean())
    if sig < 1e-8:
        return 99.0
    return 10 * math.log10(sig / (float(((ref - dec) ** 2).mean()) + 1e-12))


def float_to_pcm16(pcm):
    return np.clip(np.round(pcm * 32767.0), -32768, 32767).astype('<i2').tobytes()


def write_bank(bank, waves, path):
    """Writes a little-endian XACT wave bank (same version). waves: one (tag, payload) per entry, MS-ADPCM or
    16-bit PCM."""
    e = '<'
    align = bank.alignment or 4
    flags = bank.flags & ~FLAG_SEEKTABLES
    bankdata = struct.pack(e + 'II', flags, bank.count) + bank.name.encode('ascii').ljust(64, b'\0')
    bankdata += struct.pack(e + 'IIIIQ', 24, bank.name_size, bank.alignment, 0, bank.build_time)
    data = bytearray()
    meta = bytearray()
    for entry, (tag, blocks) in zip(bank.entries, waves):
        while len(data) % align:
            data.append(0)
        if tag == TAG_ADPCM:
            fmt = TAG_ADPCM | (entry['channels'] << 2) | (entry['rate'] << 5) | (ADPCM_ALIGN_FIELD << 23)
        else:
            fmt = TAG_PCM | (entry['channels'] << 2) | (entry['rate'] << 5) | ((entry['channels'] * 2) << 23) | (1 << 31)
        loop_total = entry['loop_total']
        meta += struct.pack(e + '6I', (entry['duration'] << 4) | entry['flags'], fmt, len(data), len(blocks),
                            entry['loop_start'], loop_total)
        data += blocks
    header_len = 12 + 5 * 8
    off_bank = header_len
    off_meta = off_bank + len(bankdata)
    off_seek = off_meta + len(meta)
    off_names = off_seek
    off_data = off_names
    off_data = (off_data + align - 1) // align * align if align > 1 else off_data
    out = bytearray(b'WBND' + struct.pack(e + 'II', bank.version, bank.header_version))
    out += struct.pack(e + '10I', off_bank, len(bankdata), off_meta, len(meta), off_seek, 0, off_names, 0,
                       off_data, len(data))
    out += bankdata + meta
    out += b'\0' * (off_data - len(out))
    out += data
    with open(path, 'wb') as f:
        f.write(out)
    return len(out)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('out_dir')
    ap.add_argument('banks', nargs='+')
    ap.add_argument('--gain-db', default='auto')
    ap.add_argument('--report')
    ap.add_argument('--pcm-under-db', type=float, default=25.0,
                    help='keep an entry as 16-bit PCM when its MS-ADPCM SNR is under this (0: never)')
    a = ap.parse_args()
    os.makedirs(a.out_dir, exist_ok=True)
    banks = [Bank(p) for p in a.banks]
    report = {'banks': {}, 'adpcm_bytes_per_channel_block': ADPCM_PER_CHANNEL}
    with tempfile.TemporaryDirectory() as tmp:
        cache = {}
        peak = 0.0
        for bank in banks:
            for entry in bank.entries:
                data = bank.wave(entry)
                pcm = xma_to_float(data, entry, tmp) if entry['tag'] == TAG_XMA else raw_to_float(data, entry, bank.e)
                path = os.path.join(tmp, f"{bank.name}_{entry['index']}.f32")
                pcm.tofile(path)
                cache[(bank.name, entry['index'])] = (path, pcm.shape)
                peak = max(peak, float(np.abs(pcm).max()) if len(pcm) else 0.0)
        if a.gain_db == 'auto':
            gain_db = min(0.0, -20 * math.log10(peak / 0.999)) if peak > 0 else 0.0
        else:
            gain_db = float(a.gain_db)
        gain = 10 ** (gain_db / 20)
        report['peak_before'] = peak
        report['gain_db'] = gain_db
        for bank in banks:
            waves = []
            for entry in bank.entries:
                path, shape = cache[(bank.name, entry['index'])]
                pcm = np.fromfile(path, dtype='<f4').reshape(shape) * gain
                blocks = float_to_adpcm(pcm, entry['rate'], tmp)
                snr = adpcm_snr(blocks, pcm, entry['rate'], tmp) if a.pcm_under_db > 0 else 99.0
                if snr < a.pcm_under_db:
                    waves.append((TAG_PCM, float_to_pcm16(pcm)))
                    report.setdefault('pcm_entries', []).append([bank.name, entry['index'], round(snr, 1)])
                else:
                    waves.append((TAG_ADPCM, blocks))
                os.remove(path)
            out = os.path.join(a.out_dir, os.path.basename(bank.path))
            size = write_bank(bank, waves, out)
            report['banks'][bank.name] = dict(entries=bank.count, version=bank.version,
                                              streaming=bool(bank.flags & FLAG_STREAMING),
                                              size_in=len(bank.raw), size_out=size,
                                              formats_in=sorted({e['tag'] for e in bank.entries}))
            print(f'{bank.name}: {bank.count} entries, {len(bank.raw)} -> {size} bytes')
    print(f"peak {report['peak_before']:.4f}, gain {gain_db:+.2f} dB")
    if a.report:
        with open(a.report, 'w') as f:
            json.dump(report, f, indent=1)


if __name__ == '__main__':
    main()
