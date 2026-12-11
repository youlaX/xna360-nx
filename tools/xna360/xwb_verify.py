"""Checks a converted wave bank against its original: reads the new bank the way FAudio does (FACT.c rules for MS-ADPCM
entries), decodes each entry with ffmpeg and compares it with the original's decode at the recorded gain.

Usage: python -I xwb_verify.py <original.xwb> <converted.xwb> <gain_db>
Prints the worst SNR and any entry under 25 dB; exits 1 on a structural error or a bad entry.
"""
import math
import os
import struct
import subprocess
import sys
import tempfile

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from xwb_to_adpcm import Bank, TAG_ADPCM, TAG_PCM, TAG_XMA, raw_to_float, xma_to_float  # noqa: E402


def adpcm_decode(blocks, ch, rate, block_align, tmp):
    spb = ((block_align // ch) - 6) * 2
    fmt = struct.pack('<HHIIHHHHH', 2, ch, rate, rate * block_align // spb, block_align, 4, 32, spb, 7)
    fmt += b''.join(struct.pack('<hh', *c) for c in [(256, 0), (512, -256), (0, 0), (192, 64), (240, 0), (460, -208),
                                                       (392, -232)])
    body = b'WAVE' + b'fmt ' + struct.pack('<I', len(fmt)) + fmt + b'data' + struct.pack('<I', len(blocks)) + blocks
    p = os.path.join(tmp, 'v.wav')
    open(p, 'wb').write(b'RIFF' + struct.pack('<I', len(body)) + body)
    out = subprocess.run(['ffmpeg', '-v', 'error', '-i', p, '-f', 'f32le', '-'], check=True,
                         stdout=subprocess.PIPE).stdout
    return np.frombuffer(out, dtype='<f4').reshape(-1, ch)


def main(orig_path, conv_path, gain_db):
    gain = 10 ** (float(gain_db) / 20)
    orig, conv = Bank(orig_path), Bank(conv_path)
    bad = []
    assert conv.e == '<' and conv.count == orig.count and conv.name == orig.name, 'header mismatch'
    assert not conv.flags & 0x80000, 'seek-table flag left on'
    worst = 99.0
    pcm_count = 0
    with tempfile.TemporaryDirectory() as tmp:
        for eo, ec in zip(orig.entries, conv.entries):
            assert ec['tag'] in (TAG_ADPCM, TAG_PCM) and ec['channels'] == eo['channels'] and ec['rate'] == eo['rate']
            assert ec['duration'] == eo['duration'] and ec['offset'] % max(conv.alignment, 1) == 0
            if ec['tag'] == TAG_PCM:
                assert ec['bits'] == 1 and ec['align'] == 2 * ec['channels'] and ec['length'] == 2 * ec['channels'] * ec['duration']
                new = raw_to_float(conv.wave(ec), ec, '<')
                pcm_count += 1
            else:
                block_align = (ec['align'] + 22) * ec['channels']
                assert ec['length'] % block_align == 0
                # FAudio's duration from the play region (FACT_WaveBank_GetWaveProperties) must cover the entry
                faudio_dur = ec['length'] // ((ec['align'] + 22) * ec['channels']) * ((ec['align'] + 16) * 2)
                assert faudio_dur >= ec['duration'], (faudio_dur, ec['duration'])
                new = adpcm_decode(conv.wave(ec), ec['channels'], ec['rate'], block_align, tmp)[:ec['duration']]
            data = orig.wave(eo)
            ref = (xma_to_float(data, eo, tmp) if eo['tag'] == TAG_XMA else raw_to_float(data, eo, orig.e)) * gain
            ref = np.clip(ref, -1, 1)
            n = min(len(new), len(ref))
            err = new[:n] - ref[:n]
            p_sig = float((ref[:n] ** 2).mean()) + 1e-12
            snr = 10 * math.log10(p_sig / (float((err ** 2).mean()) + 1e-12))
            if p_sig > 1e-8:
                worst = min(worst, snr)
                if snr < float(os.environ.get('MIN_SNR', '25')):
                    bad.append((eo['index'], round(snr, 1)))
    print(f'{conv.name}: {conv.count} entries checked ({pcm_count} PCM), worst SNR {worst:.1f} dB, under 25 dB: {bad}')
    return 1 if bad else 0


if __name__ == '__main__':
    sys.exit(main(*sys.argv[1:4]))
