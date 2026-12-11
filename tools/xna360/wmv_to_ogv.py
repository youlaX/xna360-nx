"""Converts XNA videos (WMV) to Ogg Theora, the format FNA's VideoPlayer reads. FNA's VideoReader looks for a .ogv
next to the .wmv the content names, so the output keeps the stem.

Usage: python -I wmv_to_ogv.py <in.wmv> <out.ogv>
"""
import subprocess
import sys


def main(src, dst):
    subprocess.run(['ffmpeg', '-v', 'error', '-y', '-i', src, '-c:v', 'libtheora', '-q:v', '7',
                    '-c:a', 'libvorbis', '-q:a', '4', dst], check=True)
    probe = subprocess.run(['ffprobe', '-v', 'error', '-show_entries', 'stream=codec_name', '-of', 'csv=p=0', dst],
                           check=True, stdout=subprocess.PIPE, text=True).stdout.split()
    assert sorted(probe) == ['theora', 'vorbis'], probe
    print(f'{dst}: {probe}')


if __name__ == '__main__':
    main(*sys.argv[1:3])
