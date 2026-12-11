"""Decrypts a retail XEX2 whose payload uses basic compression (type 1) and writes its PE image.

Usage: python -I xex_stub_decrypt.py <in.xex> <out.pe>
"""
import struct
import sys

from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

RETAIL_KEY = bytes.fromhex('20B185A59D28FDC340583FBB0896BF91')


def aes_cbc_dec(key, data):
    d = Cipher(algorithms.AES(key), modes.CBC(b'\0' * 16)).decryptor()
    return d.update(data) + d.finalize()


def main(src, dst):
    d = open(src, 'rb').read()
    magic, flags, pe_off, _, sec_off, nhdr = struct.unpack_from('>4sIIIII', d, 0)
    assert magic == b'XEX2'
    ffi = None
    for i in range(nhdr):
        key, val = struct.unpack_from('>II', d, 24 + i * 8)
        if key == 0x000003FF:
            ffi = val
    assert ffi is not None
    info_size, enc, comp = struct.unpack_from('>IHH', d, ffi)
    assert comp == 1, f'compression {comp} is not basic'
    session = aes_cbc_dec(RETAIL_KEY, d[sec_off + 0x150:sec_off + 0x160]) if enc == 1 else None
    payload = d[pe_off:]
    payload = payload[:len(payload) // 16 * 16]
    if session:
        payload = aes_cbc_dec(session, payload)
    out = bytearray()
    pos = 0
    for b in range((info_size - 8) // 8):
        data_size, zero_size = struct.unpack_from('>II', d, ffi + 8 + b * 8)
        out += payload[pos:pos + data_size]
        out += b'\0' * zero_size
        pos += data_size
    open(dst, 'wb').write(out)
    print(f'{src}: enc {enc}, {len(out)} bytes, starts {bytes(out[:2])}')


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
