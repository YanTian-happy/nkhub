# -*- coding: utf-8 -*-
"""最小 MPQ(StormLib) 读取器：列出文件名（若有 listfile）、按名取文件、解压。"""
import struct, os, zlib, bz2

# ---------- MPQ 加密表（注意：填充顺序是转置的 index1 + i*0x100）----------
_CRYPT = [0] * 0x500
_seed = 0x00100001
for _i1 in range(0x100):
    for _i2 in range(5):
        _seed = (_seed * 125 + 3) % 0x2AAAAB
        _t1 = (_seed & 0xFFFF) << 0x10
        _seed = (_seed * 125 + 3) % 0x2AAAAB
        _t2 = _seed & 0xFFFF
        _CRYPT[_i1 + _i2 * 0x100] = _t1 | _t2


def hash_string(s, htype):
    """htype: 0=table offset, 1=nameA, 2=nameB, 3=filekey"""
    if isinstance(s, str):
        s = s.encode('utf-8', 'ignore')
    seed1, seed2 = 0x7FED7FED, 0xEEEEEEEE
    for ch in s:
        ch &= 0xFF
        seed1 = (_CRYPT[htype * 0x100 + ch] ^ ((seed1 + seed2) & 0xFFFFFFFF)) & 0xFFFFFFFF
        seed2 = (ch + seed1 + seed2 + (seed2 << 5) + 3) & 0xFFFFFFFF
    return seed1


def decrypt_block(data, key):
    if not key:
        return data
    out = bytearray(data)
    n = len(out) // 4
    seed = 0xEEEEEEEE
    for i in range(n):
        seed = (seed + _CRYPT[0x400 + (key & 0xFF)]) & 0xFFFFFFFF
        ch = struct.unpack_from('<I', out, i * 4)[0]
        ch = (ch ^ (key + seed)) & 0xFFFFFFFF
        struct.pack_into('<I', out, i * 4, ch)
        key = ((((~key) << 0x15) + 0x11111111) & 0xFFFFFFFF) | (key >> 0x0B)
        key &= 0xFFFFFFFF
        seed = (ch + seed + (seed << 5) + 3) & 0xFFFFFFFF
    return bytes(out)


class MPQ:
    def __init__(self, path):
        self.path = path
        self.size = os.path.getsize(path)
        self.fh = open(path, 'rb')
        self._read_header()
        self._read_tables()

    def _read_header(self):
        f = self.fh
        f.seek(0)
        head = f.read(32)
        if head[:4] != b'MPQ\x1a':
            raise ValueError('不是 MPQ: ' + self.path)
        self.header_size = struct.unpack_from('<I', head, 4)[0]
        self.archive_size = struct.unpack_from('<I', head, 8)[0]
        self.format_version = struct.unpack_from('<H', head, 12)[0]
        self.sector_shift = struct.unpack_from('<H', head, 14)[0]
        self.hash_offset = struct.unpack_from('<I', head, 16)[0]
        self.block_offset = struct.unpack_from('<I', head, 20)[0]
        self.hash_count = struct.unpack_from('<I', head, 24)[0]
        self.block_count = struct.unpack_from('<I', head, 28)[0]
        self.hi_block_offset = 0
        if self.header_size >= 44:
            f.seek(32)
            ext = f.read(12)
            if len(ext) >= 12:
                self.hi_block_offset = struct.unpack_from('<Q', ext, 0)[0]

    def _read_tables(self):
        f = self.fh
        # 哈希表 / 块表固定用标准密钥加密
        HASH_KEY = 0xC3AF3770
        BLOCK_KEY = 0xEC83B3A3
        f.seek(self.hash_offset)
        raw = decrypt_block(f.read(self.hash_count * 16), HASH_KEY)
        self.hash_table = [struct.unpack_from('<IIII', raw, i * 16) for i in range(self.hash_count)]
        f.seek(self.block_offset)
        raw = decrypt_block(f.read(self.block_count * 16), BLOCK_KEY)
        self.block_table = [struct.unpack_from('<IIII', raw, i * 16) for i in range(self.block_count)]

    def find(self, name):
        n1, n2 = hash_string(name, 1), hash_string(name, 2)
        idx = hash_string(name, 0) % self.hash_count
        start = idx
        while True:
            h1, h2, loc, blk = self.hash_table[idx]
            if blk == 0xFFFFFFFF:
                return None
            if h1 == n1 and h2 == n2:
                return blk
            idx = (idx + 1) % self.hash_count
            if idx == start:
                return None

    def _block_offset(self, blk_index):
        off, csize, fsize, flags = self.block_table[blk_index]
        if self.hi_block_offset:
            self.fh.seek(self.hi_block_offset + blk_index * 2)
            hi = struct.unpack('<H', self.fh.read(2))[0]
            off += hi << 32
        return off, csize, fsize, flags

    def read_file(self, name):
        bi = self.find(name)
        if bi is None or bi >= len(self.block_table):
            return None
        off, csize, fsize, flags = self._block_offset(bi)
        # 0x80000000 = 文件存在；0x02000000 = 删除标记
        if not (flags & 0x80000000) or (flags & 0x02000000) or csize == 0:
            return None
        key = None
        if flags & 0x00010000:
            base = os.path.basename(name.replace('/', '\\'))
            key = hash_string(base, 3)
            if flags & 0x00020000:      # FIX_KEY
                key = ((key + off) ^ fsize) & 0xFFFFFFFF
        self.fh.seek(off)
        raw = self.fh.read(csize)
        if key:
            raw = decrypt_block(raw, key)
        if not (flags & 0x0000FF00):    # 未压缩
            return raw[:fsize] if fsize else raw
        return self._decompress_sectors(off, csize, fsize, flags, key, raw)

    def _decompress_sectors(self, off, csize, fsize, flags, key, raw):
        sec = 512 << self.sector_shift
        count = max(1, (fsize + sec - 1) // sec)
        if count == 1:
            data = self._expand(raw[:csize], flags)
            return data[:fsize] if fsize else data
        # 多扇区：raw 里前 (count+1)*4 是扇区偏移表（若加密已解密）
        if len(raw) < (count + 1) * 4:
            return b''
        offs = struct.unpack_from('<%dI' % (count + 1), raw, 0)
        body = raw
        out = []
        for i in range(count):
            s, e = offs[i], offs[i + 1]
            if e <= s or s >= len(body):
                out.append(b''); continue
            chunk = body[s:e]
            if len(chunk) == sec:
                out.append(chunk)
            else:
                out.append(self._expand(chunk, flags))
        return b''.join(out)[:fsize]

    def _expand(self, data, flags):
        mask = (flags & 0x0000FF00) >> 8
        out = data
        try:
            if mask & 0x02:
                out = zlib.decompress(out)
            if mask & 0x10:
                out = bz2.decompress(out)
            if mask & 0x40:
                import lzma
                out = lzma.decompress(out)
        except Exception:
            return data
        return out

    def listfile(self):
        for name in ['(listfile)', 'listfile', '(LISTFILE)']:
            data = self.read_file(name)
            if data:
                txt = data.split(b'\x00')[0].decode('utf-8', 'ignore')
                return [l.strip() for l in txt.splitlines() if l.strip()]
        return []

    def close(self):
        try: self.fh.close()
        except Exception: pass
