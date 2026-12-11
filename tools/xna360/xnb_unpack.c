/* xnb_unpack: decompresses LZX-compressed XNB files (XNA 3.1 and 4.0, any platform) into uncompressed XNB files with
 * the same header, so that tools and loaders that cannot read LZX can read them.
 *
 * The LZX decoder is a C port of FNA's src/Content/LzxDecoder.cs, itself a C# port of libmspack's lzxd.c:
 *   Copyright 2003-2004 Stuart Caie; Copyright 2011 Ali Scissons. Released under a dual MS-PL/LGPL license
 *   (see LzxDecoder-LICENSE.txt next to this file). This file keeps that dual license.
 * The frame loop follows FNA's ContentManager.GetContentReaderFromXnb.
 *
 * Build: cc -O2 -o xnb_unpack xnb_unpack.c
 * Use:   xnb_unpack <in.xnb> <out.xnb>        (an uncompressed input is copied as it is)
 */
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

enum { MIN_MATCH = 2, NUM_CHARS = 256, NUM_PRIMARY_LENGTHS = 7, NUM_SECONDARY_LENGTHS = 249,
       PRETREE_MAXSYMBOLS = 20, PRETREE_TABLEBITS = 6, MAINTREE_MAXSYMBOLS = NUM_CHARS + 50 * 8,
       MAINTREE_TABLEBITS = 12, LENGTH_MAXSYMBOLS = NUM_SECONDARY_LENGTHS + 1, LENGTH_TABLEBITS = 12,
       ALIGNED_MAXSYMBOLS = 8, ALIGNED_TABLEBITS = 7, LENTABLE_SAFETY = 64 };
enum { BT_INVALID = 0, BT_VERBATIM = 1, BT_ALIGNED = 2, BT_UNCOMPRESSED = 3 };

/* Input stream: reading past the end gives 0xFF, as (byte)Stream.ReadByte() does in the C# original. */
typedef struct { const uint8_t *d; long len, pos; } In;
static int rb(In *s) { int v = s->pos < s->len ? s->d[s->pos] : 0xFF; s->pos++; return v; }

typedef struct { uint32_t buf; int left; In *s; } Bits;
static void bits_init(Bits *b) { b->buf = 0; b->left = 0; }
static void ensure(Bits *b, int n) {
    while (b->left < n) {
        int lo = rb(b->s), hi = rb(b->s);
        b->buf |= (uint32_t)((hi << 8) | lo) << (32 - 16 - b->left);
        b->left += 16;
    }
}
static uint32_t peek(Bits *b, int n) { return b->buf >> (32 - n); }
static void drop(Bits *b, int n) { b->buf <<= n; b->left -= n; }
static uint32_t readbits(Bits *b, int n) {
    if (!n) return 0;
    ensure(b, n);
    uint32_t r = peek(b, n);
    drop(b, n);
    return r;
}

static uint8_t extra_bits[52];
static uint32_t position_base[51];

typedef struct {
    uint32_t R0, R1, R2, block_length, block_remaining, window_size, window_posn;
    int main_elements, header_read, block_type;
    uint16_t PRETREE_table[(1 << PRETREE_TABLEBITS) + (PRETREE_MAXSYMBOLS << 1)];
    uint8_t PRETREE_len[PRETREE_MAXSYMBOLS + LENTABLE_SAFETY];
    uint16_t MAINTREE_table[(1 << MAINTREE_TABLEBITS) + (MAINTREE_MAXSYMBOLS << 1)];
    uint8_t MAINTREE_len[MAINTREE_MAXSYMBOLS + LENTABLE_SAFETY];
    uint16_t LENGTH_table[(1 << LENGTH_TABLEBITS) + (LENGTH_MAXSYMBOLS << 1)];
    uint8_t LENGTH_len[LENGTH_MAXSYMBOLS + LENTABLE_SAFETY];
    uint16_t ALIGNED_table[(1 << ALIGNED_TABLEBITS) + (ALIGNED_MAXSYMBOLS << 1)];
    uint8_t ALIGNED_len[ALIGNED_MAXSYMBOLS + LENTABLE_SAFETY];
    uint8_t *window;
} Lzx;

static void lzx_init(Lzx *st, int window) {
    for (int i = 0, j = 0; i <= 50; i += 2) {
        extra_bits[i] = extra_bits[i + 1] = (uint8_t)j;
        if (i != 0 && j < 17) j++;
    }
    for (int i = 0, j = 0; i <= 50; i++) { position_base[i] = (uint32_t)j; j += 1 << extra_bits[i]; }
    memset(st, 0, sizeof *st);
    st->window_size = 1u << window;
    st->window = malloc(st->window_size);
    memset(st->window, 0xDC, st->window_size);
    int posn_slots = window == 20 ? 42 : window == 21 ? 50 : window << 1;
    st->R0 = st->R1 = st->R2 = 1;
    st->main_elements = NUM_CHARS + (posn_slots << 3);
    st->block_type = BT_INVALID;
}

static int make_table(uint32_t nsyms, uint32_t nbits, const uint8_t *length, uint16_t *table) {
    uint32_t pos = 0, table_mask = 1u << nbits, bit_mask = table_mask >> 1, next_symbol = bit_mask, leaf, fill;
    int bit_num = 1;
    while (bit_num <= (int)nbits) {
        for (uint32_t sym = 0; sym < nsyms; sym++)
            if (length[sym] == bit_num) {
                leaf = pos;
                if ((pos += bit_mask) > table_mask) return 1;
                for (fill = bit_mask; fill-- > 0;) table[leaf++] = (uint16_t)sym;
            }
        bit_mask >>= 1;
        bit_num++;
    }
    if (pos != table_mask) {
        for (uint32_t sym = pos; sym < table_mask; sym++) table[sym] = 0;
        pos <<= 16; table_mask <<= 16; bit_mask = 1u << 15;
        while (bit_num <= 16) {
            for (uint32_t sym = 0; sym < nsyms; sym++)
                if (length[sym] == bit_num) {
                    leaf = pos >> 16;
                    for (fill = 0; fill < (uint32_t)bit_num - nbits; fill++) {
                        if (table[leaf] == 0) {
                            table[next_symbol << 1] = 0;
                            table[(next_symbol << 1) + 1] = 0;
                            table[leaf] = (uint16_t)(next_symbol++);
                        }
                        leaf = (uint32_t)table[leaf] << 1;
                        if ((pos >> (15 - fill)) & 1) leaf++;
                    }
                    table[leaf] = (uint16_t)sym;
                    if ((pos += bit_mask) > table_mask) return 1;
                }
            bit_mask >>= 1;
            bit_num++;
        }
    }
    if (pos == table_mask) return 0;
    for (uint32_t sym = 0; sym < nsyms; sym++) if (length[sym]) return 1;
    return 0;
}

static uint32_t huffsym(const uint16_t *table, const uint8_t *lengths, uint32_t nsyms, uint32_t nbits, Bits *b) {
    uint32_t i, j;
    ensure(b, 16);
    if ((i = table[peek(b, (int)nbits)]) >= nsyms) {
        j = 1u << (32 - nbits);
        do {
            j >>= 1; i <<= 1; i |= (b->buf & j) ? 1 : 0;
            if (!j) return 0;
        } while ((i = table[i]) >= nsyms);
    }
    drop(b, lengths[i]);
    return i;
}

static void read_lengths(Lzx *st, uint8_t *lens, uint32_t first, uint32_t last, Bits *b) {
    for (int x = 0; x < 20; x++) st->PRETREE_len[x] = (uint8_t)readbits(b, 4);
    make_table(PRETREE_MAXSYMBOLS, PRETREE_TABLEBITS, st->PRETREE_len, st->PRETREE_table);
    for (uint32_t x = first; x < last;) {
        int z = (int)huffsym(st->PRETREE_table, st->PRETREE_len, PRETREE_MAXSYMBOLS, PRETREE_TABLEBITS, b);
        uint32_t y;
        if (z == 17) { y = readbits(b, 4) + 4; while (y-- != 0) lens[x++] = 0; }
        else if (z == 18) { y = readbits(b, 5) + 20; while (y-- != 0) lens[x++] = 0; }
        else if (z == 19) {
            y = readbits(b, 1) + 4;
            z = (int)huffsym(st->PRETREE_table, st->PRETREE_len, PRETREE_MAXSYMBOLS, PRETREE_TABLEBITS, b);
            z = lens[x] - z; if (z < 0) z += 17;
            while (y-- != 0) lens[x++] = (uint8_t)z;
        } else { z = lens[x] - z; if (z < 0) z += 17; lens[x++] = (uint8_t)z; }
    }
}

/* Decodes one frame of out_len bytes from in_len bytes at s->pos; appends to out. Returns 0 on success. */
static int lzx_decompress(Lzx *st, In *s, int in_len, uint8_t *out, int out_len) {
    Bits b = { 0, 0, s };
    long startpos = s->pos, endpos = s->pos + in_len;
    uint8_t *window = st->window;
    uint32_t window_posn = st->window_posn, window_size = st->window_size, R0 = st->R0, R1 = st->R1, R2 = st->R2;
    int togo = out_len;
    bits_init(&b);
    if (!st->header_read) {
        if (readbits(&b, 1)) { readbits(&b, 16); readbits(&b, 16); }  /* Intel E8 size: unused by XNB */
        st->header_read = 1;
    }
    while (togo > 0) {
        if (st->block_remaining == 0) {
            if (st->block_type == BT_UNCOMPRESSED) {
                if (st->block_length & 1) rb(s);
                bits_init(&b);
            }
            st->block_type = (int)readbits(&b, 3);
            uint32_t i = readbits(&b, 16), j = readbits(&b, 8);
            st->block_remaining = st->block_length = (i << 8) | j;
            switch (st->block_type) {
            case BT_ALIGNED:
                for (i = 0; i < 8; i++) st->ALIGNED_len[i] = (uint8_t)readbits(&b, 3);
                make_table(ALIGNED_MAXSYMBOLS, ALIGNED_TABLEBITS, st->ALIGNED_len, st->ALIGNED_table);
                /* fall through */
            case BT_VERBATIM:
                read_lengths(st, st->MAINTREE_len, 0, 256, &b);
                read_lengths(st, st->MAINTREE_len, 256, (uint32_t)st->main_elements, &b);
                make_table(MAINTREE_MAXSYMBOLS, MAINTREE_TABLEBITS, st->MAINTREE_len, st->MAINTREE_table);
                read_lengths(st, st->LENGTH_len, 0, NUM_SECONDARY_LENGTHS, &b);
                make_table(LENGTH_MAXSYMBOLS, LENGTH_TABLEBITS, st->LENGTH_len, st->LENGTH_table);
                break;
            case BT_UNCOMPRESSED: {
                ensure(&b, 16);
                if (b.left > 16) s->pos -= 2;
                uint32_t r[3];
                for (int k = 0; k < 3; k++) {
                    uint32_t lo = rb(s), ml = rb(s), mh = rb(s), hi = rb(s);
                    r[k] = lo | ml << 8 | mh << 16 | hi << 24;
                }
                R0 = r[0]; R1 = r[1]; R2 = r[2];
                break;
            }
            default:
                return -1;
            }
        }
        if (s->pos > startpos + in_len && (s->pos > startpos + in_len + 2 || b.left < 16)) return -2;
        int this_run;
        while ((this_run = (int)st->block_remaining) > 0 && togo > 0) {
            if (this_run > togo) this_run = togo;
            togo -= this_run;
            st->block_remaining -= (uint32_t)this_run;
            window_posn &= window_size - 1;
            if (window_posn + (uint32_t)this_run > window_size) return -3;
            if (st->block_type == BT_UNCOMPRESSED) {
                if (s->pos + this_run > endpos) return -4;
                memcpy(window + window_posn, s->d + s->pos, (size_t)this_run);
                s->pos += this_run;
                window_posn += (uint32_t)this_run;
                continue;
            }
            int aligned = st->block_type == BT_ALIGNED;
            while (this_run > 0) {
                int main_element = (int)huffsym(st->MAINTREE_table, st->MAINTREE_len, MAINTREE_MAXSYMBOLS,
                                                MAINTREE_TABLEBITS, &b);
                if (main_element < NUM_CHARS) { window[window_posn++] = (uint8_t)main_element; this_run--; continue; }
                main_element -= NUM_CHARS;
                int match_length = main_element & NUM_PRIMARY_LENGTHS;
                if (match_length == NUM_PRIMARY_LENGTHS)
                    match_length += (int)huffsym(st->LENGTH_table, st->LENGTH_len, LENGTH_MAXSYMBOLS, LENGTH_TABLEBITS, &b);
                match_length += MIN_MATCH;
                int match_offset = main_element >> 3;
                if (match_offset > 2) {
                    if (!aligned) {
                        if (match_offset != 3)
                            match_offset = (int)position_base[match_offset] - 2 + (int)readbits(&b, extra_bits[match_offset]);
                        else
                            match_offset = 1;
                    } else {
                        int extra = extra_bits[match_offset];
                        match_offset = (int)position_base[match_offset] - 2;
                        if (extra > 3) {
                            match_offset += (int)readbits(&b, extra - 3) << 3;
                            match_offset += (int)huffsym(st->ALIGNED_table, st->ALIGNED_len, ALIGNED_MAXSYMBOLS, ALIGNED_TABLEBITS, &b);
                        } else if (extra == 3) {
                            match_offset += (int)huffsym(st->ALIGNED_table, st->ALIGNED_len, ALIGNED_MAXSYMBOLS, ALIGNED_TABLEBITS, &b);
                        } else if (extra > 0) {
                            match_offset += (int)readbits(&b, extra);
                        } else {
                            match_offset = 1;
                        }
                    }
                    R2 = R1; R1 = R0; R0 = (uint32_t)match_offset;
                } else if (match_offset == 0) {
                    match_offset = (int)R0;
                } else if (match_offset == 1) {
                    match_offset = (int)R1; R1 = R0; R0 = (uint32_t)match_offset;
                } else {
                    match_offset = (int)R2; R2 = R0; R0 = (uint32_t)match_offset;
                }
                int rundest = (int)window_posn, runsrc;
                this_run -= match_length;
                if ((int)window_posn >= match_offset) {
                    runsrc = rundest - match_offset;
                } else {
                    runsrc = rundest + ((int)window_size - match_offset);
                    int copy_length = match_offset - (int)window_posn;
                    if (copy_length < match_length) {
                        match_length -= copy_length;
                        window_posn += (uint32_t)copy_length;
                        while (copy_length-- > 0) window[rundest++] = window[runsrc++];
                        runsrc = 0;
                    }
                }
                window_posn += (uint32_t)match_length;
                while (match_length-- > 0) window[rundest++] = window[runsrc++];
            }
        }
    }
    if (togo != 0) return -5;
    int start = (int)window_posn;
    if (start == 0) start = (int)window_size;
    start -= out_len;
    memcpy(out, window + start, (size_t)out_len);
    st->window_posn = window_posn; st->R0 = R0; st->R1 = R1; st->R2 = R2;
    return 0;
}

static uint8_t *read_file(const char *p, long *len) {
    FILE *f = fopen(p, "rb");
    if (!f) return NULL;
    fseek(f, 0, SEEK_END); *len = ftell(f); fseek(f, 0, SEEK_SET);
    uint8_t *d = malloc((size_t)*len + 1);
    if (fread(d, 1, (size_t)*len, f) != (size_t)*len) { fclose(f); free(d); return NULL; }
    fclose(f);
    return d;
}

static uint32_t le32(const uint8_t *p) { return p[0] | p[1] << 8 | p[2] << 16 | (uint32_t)p[3] << 24; }
static void put32(uint8_t *p, uint32_t v) { p[0] = v; p[1] = v >> 8; p[2] = v >> 16; p[3] = v >> 24; }

int main(int argc, char **argv) {
    if (argc != 3) { fprintf(stderr, "usage: xnb_unpack <in.xnb> <out.xnb>\n"); return 2; }
    long len;
    uint8_t *d = read_file(argv[1], &len);
    if (!d || len < 10 || memcmp(d, "XNB", 3)) { fprintf(stderr, "%s: not an XNB file\n", argv[1]); return 1; }
    uint8_t *out_buf;
    long out_len;
    if (!(d[5] & 0x80)) {
        out_buf = d; out_len = len;
    } else {
        uint32_t compressed_size = le32(d + 6) - 14, decompressed_size = le32(d + 10);
        uint8_t *dec = malloc(decompressed_size + 0x10000);
        In s = { d + 14, (long)compressed_size, 0 };
        Lzx *st = malloc(sizeof *st);
        lzx_init(st, 16);
        uint32_t got = 0;
        long pos = 0;
        while (pos < (long)compressed_size) {
            int hi = rb(&s), lo = rb(&s);
            int block_size = (hi << 8) | lo, frame_size = 0x8000;
            if (hi == 0xFF) {
                hi = lo; lo = rb(&s); frame_size = (hi << 8) | lo;
                hi = rb(&s); lo = rb(&s); block_size = (hi << 8) | lo;
                pos += 5;
            } else {
                pos += 2;
            }
            if (block_size == 0 || frame_size == 0) break;
            if (got + (uint32_t)frame_size > decompressed_size + 0x10000) { fprintf(stderr, "%s: overrun\n", argv[1]); return 1; }
            int r = lzx_decompress(st, &s, block_size, dec + got, frame_size);
            if (r) { fprintf(stderr, "%s: LZX error %d at frame offset %u\n", argv[1], r, got); return 1; }
            pos += block_size;
            got += (uint32_t)frame_size;
            s.pos = pos;
        }
        if (got != decompressed_size) {
            fprintf(stderr, "%s: decompressed %u bytes, header says %u\n", argv[1], got, decompressed_size);
            return 1;
        }
        out_len = 10 + (long)decompressed_size;
        out_buf = malloc((size_t)out_len);
        memcpy(out_buf, d, 6);
        out_buf[5] &= 0x7F;
        put32(out_buf + 6, (uint32_t)out_len);
        memcpy(out_buf + 10, dec, decompressed_size);
    }
    FILE *f = fopen(argv[2], "wb");
    if (!f || fwrite(out_buf, 1, (size_t)out_len, f) != (size_t)out_len) { fprintf(stderr, "%s: write failed\n", argv[2]); return 1; }
    fclose(f);
    return 0;
}
