#ifndef _CRT_SECURE_NO_WARNINGS
#define _CRT_SECURE_NO_WARNINGS
#endif
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#pragma pack(push, 1)
typedef struct OverlayTrailer {
    uint64_t payloadOffset;
    uint64_t payloadSize;
    uint64_t payloadFnv1a;
    char magic[8]; /* "UBXMON01" */
} OverlayTrailer;
#pragma pack(pop)

#define CHUNK_SIZE (4 * 1024 * 1024)
#define TRAILER_MAGIC "UBXMON01"

static uint64_t fnv1a_update(uint64_t hash, const unsigned char *buf, size_t len) {
    for (size_t i = 0; i < len; ++i) {
        hash ^= (uint64_t)buf[i];
        hash *= 1099511628211ULL;
    }
    return hash;
}

static int file_seek64(FILE *f, uint64_t offset, int origin) {
#ifdef _WIN32
    return _fseeki64(f, (long long)offset, origin);
#else
    return fseeko(f, (off_t)offset, origin);
#endif
}

static int64_t file_tell64(FILE *f) {
#ifdef _WIN32
    return (int64_t)_ftelli64(f);
#else
    return (int64_t)ftello(f);
#endif
}

static void write_u64_le(unsigned char *dst, uint64_t v) {
    for (int i = 0; i < 8; ++i) {
        dst[i] = (unsigned char)((v >> (i * 8)) & 0xFFu);
    }
}

static uint64_t read_u64_le(const unsigned char *src) {
    uint64_t v = 0;
    for (int i = 0; i < 8; ++i) {
        v |= ((uint64_t)src[i]) << (i * 8);
    }
    return v;
}

static int copy_stream(FILE *src, FILE *dst, uint64_t *outBytes, uint64_t *outHash) {
    unsigned char *buf = (unsigned char *)malloc(CHUNK_SIZE);
    if (!buf) {
        fprintf(stderr, "pack_overlay: out of memory\n");
        return 0;
    }
    uint64_t total = 0;
    uint64_t hash = 14695981039346656037ULL;
    for (;;) {
        size_t n = fread(buf, 1, CHUNK_SIZE, src);
        if (n > 0) {
            if (fwrite(buf, 1, n, dst) != n) {
                fprintf(stderr, "pack_overlay: write failed\n");
                free(buf);
                return 0;
            }
            if (outHash) hash = fnv1a_update(hash, buf, n);
            total += (uint64_t)n;
        }
        if (n < CHUNK_SIZE) {
            if (ferror(src)) {
                fprintf(stderr, "pack_overlay: read failed\n");
                free(buf);
                return 0;
            }
            break;
        }
    }
    free(buf);
    if (outBytes) *outBytes = total;
    if (outHash) *outHash = hash;
    return 1;
}

static int verify_packed(const char *path, uint64_t expOffset, uint64_t expSize, uint64_t expHash) {
    FILE *f = fopen(path, "rb");
    if (!f) {
        fprintf(stderr, "pack_overlay: cannot reopen output for verify: %s\n", path);
        return 0;
    }
    if (file_seek64(f, 0, SEEK_END) != 0) {
        fclose(f);
        return 0;
    }
    int64_t totalSize = file_tell64(f);
    if (totalSize < 32) {
        fclose(f);
        return 0;
    }
    if (file_seek64(f, (uint64_t)(totalSize - 32), SEEK_SET) != 0) {
        fclose(f);
        return 0;
    }
    unsigned char raw[32];
    if (fread(raw, 1, 32, f) != 32) {
        fclose(f);
        return 0;
    }
    uint64_t off = read_u64_le(raw);
    uint64_t sz = read_u64_le(raw + 8);
    uint64_t h = read_u64_le(raw + 16);
    if (memcmp(raw + 24, TRAILER_MAGIC, 8) != 0) {
        fprintf(stderr, "pack_overlay: verify failed (bad magic)\n");
        fclose(f);
        return 0;
    }
    if (off != expOffset || sz != expSize || h != expHash || off + sz + 32 != (uint64_t)totalSize) {
        fprintf(stderr, "pack_overlay: verify failed (trailer mismatch)\n");
        fclose(f);
        return 0;
    }

    /* Check MZ header of both stub and payload */
    unsigned char mz[2];
    if (file_seek64(f, 0, SEEK_SET) != 0 || fread(mz, 1, 2, f) != 2 || mz[0] != 'M' || mz[1] != 'Z') {
        fprintf(stderr, "pack_overlay: verify failed (stub missing MZ header)\n");
        fclose(f);
        return 0;
    }
    if (file_seek64(f, off, SEEK_SET) != 0 || fread(mz, 1, 2, f) != 2 || mz[0] != 'M' || mz[1] != 'Z') {
        fprintf(stderr, "pack_overlay: verify failed (payload missing MZ header)\n");
        fclose(f);
        return 0;
    }
    fclose(f);
    return 1;
}

int main(int argc, char **argv) {
    if (argc != 4) {
        fprintf(stderr, "Usage: pack_overlay <stub.exe> <payload.exe> <output.exe>\n");
        return 2;
    }
    const char *stubPath = argv[1];
    const char *payloadPath = argv[2];
    const char *outPath = argv[3];

    FILE *fStub = fopen(stubPath, "rb");
    if (!fStub) {
        fprintf(stderr, "pack_overlay: cannot open stub: %s\n", stubPath);
        return 1;
    }
    FILE *fPayload = fopen(payloadPath, "rb");
    if (!fPayload) {
        fprintf(stderr, "pack_overlay: cannot open payload: %s\n", payloadPath);
        fclose(fStub);
        return 1;
    }
    FILE *fOut = fopen(outPath, "wb");
    if (!fOut) {
        fprintf(stderr, "pack_overlay: cannot create output: %s\n", outPath);
        fclose(fStub);
        fclose(fPayload);
        return 1;
    }

    uint64_t stubBytes = 0;
    uint64_t payloadBytes = 0;
    uint64_t payloadHash = 0;

    if (!copy_stream(fStub, fOut, &stubBytes, NULL)) {
        fclose(fStub);
        fclose(fPayload);
        fclose(fOut);
        return 1;
    }
    if (!copy_stream(fPayload, fOut, &payloadBytes, &payloadHash)) {
        fclose(fStub);
        fclose(fPayload);
        fclose(fOut);
        return 1;
    }

    unsigned char trailer[32];
    write_u64_le(trailer, stubBytes);
    write_u64_le(trailer + 8, payloadBytes);
    write_u64_le(trailer + 16, payloadHash);
    memcpy(trailer + 24, TRAILER_MAGIC, 8);
    if (fwrite(trailer, 1, 32, fOut) != 32) {
        fprintf(stderr, "pack_overlay: failed writing trailer\n");
        fclose(fStub);
        fclose(fPayload);
        fclose(fOut);
        return 1;
    }

    fclose(fStub);
    fclose(fPayload);
    if (fclose(fOut) != 0) {
        fprintf(stderr, "pack_overlay: failed closing output\n");
        return 1;
    }

    if (!verify_packed(outPath, stubBytes, payloadBytes, payloadHash)) {
        return 1;
    }

    printf("Packed OK: stub=%llu payload=%llu total=%llu fnv1a=%016llx\n",
        (unsigned long long)stubBytes,
        (unsigned long long)payloadBytes,
        (unsigned long long)(stubBytes + payloadBytes + 32),
        (unsigned long long)payloadHash);
    return 0;
}
