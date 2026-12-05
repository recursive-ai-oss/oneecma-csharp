#!/usr/bin/env python3
"""Compares two locale-sweep outputs (reference first, engine second): a per-family table of mismatches, and with
--show FAMILY the differing lines. Lines whose id is listed in a deviations file (--deviations, `id | reason`, a trailing
`*` matches a prefix) count as documented."""
import sys, collections

def load(p):
    d = collections.OrderedDict()
    for line in open(p, encoding='utf-8', newline='\n'):
        line = line.rstrip('\n')
        if '\t' in line:
            k, v = line.split('\t', 1)
            d[k] = v
    return d

args = sys.argv[1:]
show = None; dev = None; limit = 8
while args and args[0].startswith('--'):
    if args[0] == '--show': show = args[1]
    elif args[0] == '--deviations': dev = args[1]
    elif args[0] == '--limit': limit = int(args[1])
    args = args[2:]
def norm(t):
    # The reference prints U+0020 where CLDR has U+202F (narrow no-break space) before day periods; both count as equal.
    return t.replace('\u202f', ' ')
ref, eng = load(args[0]), load(args[1])
documented = []
if dev:
    for line in open(dev, encoding='utf-8'):
        line = line.strip()
        if line and not line.startswith('#'):
            documented.append(line.split('|')[0].strip())
def is_doc(k):
    return any(k == d or (d.endswith('*') and k.startswith(d[:-1])) for d in documented)
fam = collections.defaultdict(lambda: [0, 0, 0])
bad = []
for k, v in ref.items():
    f = k.rsplit('.', 1)[0] if k.count('.') >= 2 else k.split('.')[0]
    fam[f][0] += 1
    if eng.get(k) == v or (eng.get(k) is not None and norm(eng[k]) == norm(v)):
        fam[f][1] += 1
    elif is_doc(k):
        fam[f][2] += 1
    else:
        bad.append(k)
for k in eng:
    if k not in ref: bad.append(k)
if show is None:
    print('%-14s %7s %7s %7s' % ('family', 'rows', 'match', 'doc'))
    for f, (n, m, d) in sorted(fam.items()):
        print('%-14s %7d %7d %7d  %s' % (f, n, m, d, '' if n == m + d else 'DIFF %d' % (n - m - d)))
    print('total', sum(x[0] for x in fam.values()), 'match', sum(x[1] for x in fam.values()), 'documented', sum(x[2] for x in fam.values()), 'unexplained', len(bad))
else:
    n = 0
    for k in bad:
        if k.startswith(show):
            print(k); print('  node:', ref.get(k)); print('  ours:', eng.get(k)); n += 1
            if n >= limit: break
