#!/usr/bin/env python3
"""Generates src/RecursiveAI.OneEcma/Intl/Data/Generated/tzdb.bin from a tzdata source archive.

The blob holds the offset rules of every zone and link of the IANA time zone database, so the engine's default time zone
source gives the same answers on every operating system. Zones with identical rules (a link and its target) share one entry.
Format (docs/locale-data.md, "Time zone rules"): magic OETZ, version 1, then groups of names, a POSIX TZ footer string for
instants after the last transition, the local time types and the transitions.

Usage: gen.py <tzdata-archive.tar.gz> <output.bin>   (needs the zic compiler on PATH; sha256 of the archive is printed)
"""
import hashlib, os, struct, subprocess, sys, tarfile, tempfile

archive, out = sys.argv[1], sys.argv[2]
work = tempfile.mkdtemp()
with tarfile.open(archive) as t:
    t.extractall(work)
compiled = os.path.join(work, 'compiled')
files = [f for f in ('africa', 'antarctica', 'asia', 'australasia', 'europe', 'northamerica', 'southamerica', 'etcetera', 'backward') if os.path.exists(os.path.join(work, f))]
subprocess.run(['zic', '-b', 'slim', '-d', compiled] + [os.path.join(work, f) for f in files], check=True)


def parse(path):
    data = open(path, 'rb').read()
    if data[:4] != b'TZif' or data[4:5] == b'\0':
        return None

    def header(off):
        return struct.unpack('>6l', data[off + 20:off + 44])
    isutc, isstd, leap, timecnt, typecnt, charcnt = header(0)
    off = 44 + timecnt * 5 + typecnt * 6 + charcnt + leap * 8 + isstd + isutc
    isutc, isstd, leap, timecnt, typecnt, charcnt = header(off)
    p = off + 44
    times = struct.unpack('>%dq' % timecnt, data[p:p + 8 * timecnt]); p += 8 * timecnt
    idx = list(data[p:p + timecnt]); p += timecnt
    types = [list(struct.unpack('>lBB', data[p + 6 * i:p + 6 * i + 6])) for i in range(typecnt)]
    p += typecnt * 6 + charcnt + leap * 12 + isstd + isutc
    footer = data[p:].strip(b'\n').decode('ascii')
    return list(times), idx, types, footer


def rearguard(times, idx, types):
    # Negative daylight saving time (Europe/Dublin winter, Morocco in Ramadan) is reported the way the usual
    # locale-data pipelines do: the larger offset is daylight time.
    flip = set()
    prev = 0
    for t in idx:
        if types[t][1] and types[t][0] < types[prev][0] and not types[prev][1]:
            flip.add(t); flip.add(prev)
        prev = t
    for t in flip:
        types[t][1] ^= 1


groups = {}
for root, _, names in os.walk(compiled):
    for n in names:
        full = os.path.join(root, n)
        name = os.path.relpath(full, compiled).replace(os.sep, '/')
        if name in ('posixrules', 'leapseconds', 'tzdata.zi', 'zone.tab', 'iso3166.tab', 'zone1970.tab', 'leap-seconds.list'):
            continue
        r = parse(full)
        if r is None:
            continue
        times, idx, types, footer = r
        rearguard(times, idx, types)
        key = (footer, tuple(map(tuple, types)), tuple(times), tuple(idx))
        groups.setdefault(key, []).append(name)


def varint(n):
    b = bytearray()
    while True:
        c = n & 0x7f
        n >>= 7
        if n:
            b.append(c | 0x80)
        else:
            b.append(c)
            return bytes(b)


def zig(n):
    return varint((n << 1) ^ (n >> 63) if n < 0 else n << 1)


def string(s):
    e = s.encode('utf-8')
    return varint(len(e)) + e


buf = bytearray(b'OETZ\x01')
buf += varint(len(groups))
for (footer, types, times, idx), names in sorted(groups.items(), key=lambda kv: sorted(kv[1])[0]):
    buf += varint(len(names))
    for n in sorted(names):
        buf += string(n)
    buf += string(footer)
    buf += varint(len(types))
    for off, dst, _ in types:
        buf += zig(off) + bytes([dst])
    buf += varint(len(times))
    prev = 0
    for t, i in zip(times, idx):
        buf += zig(t - prev) + varint(i)
        prev = t
open(out, 'wb').write(buf)
print(len(groups), 'groups,', sum(len(v) for v in groups.values()), 'names,', len(buf), 'bytes; archive sha256', hashlib.sha256(open(archive, 'rb').read()).hexdigest())
