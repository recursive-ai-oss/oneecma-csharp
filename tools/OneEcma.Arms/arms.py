#!/usr/bin/env python3
"""Measures arms of the engine on programs that define __run(), alternated, with an A/A, and applies a noise rule.

  arms.py --out DIR --program a.js [--program b.js] --arm stock=TREE --arm name=TREE[;--opt ...][;--set T.F=v][;ENV=v]

The first arm is the base; a second copy of it runs as "<base>-again", so the noise shows directly. TREE is a checkout of the
engine; each distinct one is built once. NOISE.md is written into DIR before the first timed run, then results.jsonl (one line
per process) and report.md. `arms.py --out DIR --report-only` reads results.jsonl again (several files may be appended).
"""
import argparse, json, os, platform, random, statistics, subprocess, sys, tempfile, time

HERE = os.path.dirname(os.path.abspath(__file__))
METRICS = [('warm', 'instructions'), ('warm', 'cycles'), ('warm', 'cpu'), ('warm', 'ms'),
           ('first', 'instructions'), ('first', 'cycles'), ('first', 'cpu'), ('first', 'ms')]

def load():
    # Windows has no load average.
    return ['%.2f' % n for n in os.getloadavg()] if hasattr(os, 'getloadavg') else []

def machine():
    if os.path.exists('/proc/cpuinfo'):
        model = next((l.split(':', 1)[1].strip() for l in open('/proc/cpuinfo') if l.startswith('model name')), '?')
    elif sys.platform == 'darwin':
        model = subprocess.run(['sysctl', '-n', 'machdep.cpu.brand_string'], capture_output=True, text=True).stdout.strip()
    else:
        model = platform.processor()
    sdk = subprocess.run(['dotnet', '--version'], capture_output=True, text=True).stdout.strip()
    return f'{model}, {os.cpu_count()} threads, .NET SDK {sdk}'

def rid():
    system = {'linux': 'linux', 'darwin': 'osx', 'win32': 'win'}[sys.platform]
    return system + ('-arm64' if platform.machine().lower() in ('arm64', 'aarch64') else '-x64')

def build(tree, out):
    env = dict(os.environ, ONEECMA_ARTIFACTS=out + '/artifacts')
    log = out + '.log'
    with open(log, 'w') as f:
        r = subprocess.run(['dotnet', 'publish', os.path.join(HERE, 'OneEcma.Arms.csproj'), '-c', 'Release', '-r', rid(), '--self-contained', 'false',
                            '-p:PublishReadyToRun=true', f'-p:EngineTree={os.path.abspath(tree)}', '-o', out], env=env, stdout=f, stderr=f)
    if r.returncode:
        sys.exit(f'build of {tree} failed, see {log}')
    return out + '/oneecma-arms.dll'

def one(dll, arm, program, mode, a, scratch):
    ctl, ack, counts = scratch + '/ctl', scratch + '/ack', scratch + '/counts'
    for p in (ctl, ack):
        if not a.no_perf and not os.path.exists(p):
            os.mkfifo(p)
    cmd = ['dotnet', dll, program, mode, '--warmup', str(a.warmup), '--iterations', str(a.iterations)] + arm['args']
    if not a.no_perf:
        cmd = ['perf', 'stat', '-x', ';', '-e', 'instructions:u,cycles:u', '-D', '-1', '--control', f'fifo:{ctl},{ack}', '-o', counts, '--'] + cmd + ['--control', ctl, ack]
    if a.cpus:
        cmd = ['taskset', '-c', a.cpus] + cmd
    r = subprocess.run(cmd, env=dict(os.environ, **arm['env']), capture_output=True, text=True, timeout=a.timeout)
    if r.returncode:
        return {'error': (r.stderr or r.stdout)[-600:]}
    row = json.loads(r.stdout.strip().splitlines()[-1])
    if not a.no_perf:
        for line in open(counts):
            parts = line.split(';')
            if len(parts) > 2 and parts[2].split(':')[0] in ('instructions', 'cycles') and parts[0].isdigit():
                row[parts[2].split(':')[0]] = int(parts[0])
    return row

def interval(values, rng):
    if len(values) < 3:
        return None
    medians = sorted(statistics.median(rng.choices(values, k=len(values))) for _ in range(10000))
    return statistics.median(values), medians[249], medians[9749]

def verdict(lo, hi, gain):
    # lo, hi: the saving in percent of the base.
    if lo > 0:
        return 'gain' if hi >= gain else f'gain below {gain:g}%'
    if hi < 0:
        return 'loss'
    return f'no gain beyond {hi:.1f}%' if hi < gain else "can't tell"

def report(out, rows, base, gain):
    again = base + '-again'
    rng = random.Random(1)
    programs = sorted({r['program'] for r in rows})
    arms = list(dict.fromkeys(r['arm'] for r in rows))
    text = ['| program | mode | metric | arm | base median | saving vs base, median [95%] | rounds | verdict |', '|---|---|---|---|---:|---|---:|---|']
    noise, errors = [], sorted({f"{r['program']} {r['arm']} {r['mode']}: {r['error'].strip().splitlines()[-1][:200]}" for r in rows if 'error' in r})
    for program in programs:
        results = {(r['mode'], r['result']) for r in rows if r['program'] == program and 'result' in r}
        if len(results) != len({m for m, _ in results}):
            errors.append(f'{program}: the arms computed different results')
        for mode, metric in METRICS:
            v = {(r['run'], r['round'], r['arm']): r[metric] for r in rows if r['program'] == program and r['mode'] == mode and metric in r}
            rounds = sorted({(k[0], k[1]) for k in v})
            paired = [k for k in rounds if (*k, base) in v and (*k, again) in v]
            if not paired:
                continue
            median = statistics.median(v[(*k, base)] for k in paired)
            aa = interval([100 * (v[(*k, again)] / v[(*k, base)] - 1) for k in paired], rng)
            if aa:
                # The rule: an interval of the A/A as wide as the gain cannot show that gain.
                width, off = aa[2] - aa[1], abs(aa[0])
                noise.append(f'| {program} | {mode} | {metric} | {aa[0]:+.2f}% [{aa[1]:+.2f}, {aa[2]:+.2f}] | {width:.2f}% | {"ok" if width < gain and off <= 1 else "too noisy"} |')
            for arm in arms:
                if arm in (base, again):
                    continue
                savings = [100 * (1 - v[(*k, arm)] / ((v[(*k, base)] + v[(*k, again)]) / 2)) for k in paired if (*k, arm) in v]
                i = interval(savings, rng)
                if i:
                    noisy = not aa or aa[2] - aa[1] >= gain or abs(aa[0]) > 1
                    said = verdict(i[1], i[2], gain)
                    # On a noisy program only what lies beyond the gain and the noise together counts.
                    beyond = gain + (max(abs(aa[1]), abs(aa[2])) if aa else float('inf'))
                    if noisy and not (i[1] > beyond or i[2] < -beyond):
                        said = "can't tell (A/A too noisy)"
                    text.append(f'| {program} | {mode} | {metric} | {arm} | {median:,.6g} | {i[0]:+.2f}% [{i[1]:+.2f}, {i[2]:+.2f}] | {len(savings)} | {said} |')
    head = [f'# Arms against `{base}`', '', f'Smallest gain that counts: {gain:g}%. A saving is positive when the arm needs less than the base.', '']
    if errors:
        head += ['## Errors', ''] + [f'- {e}' for e in errors] + ['']
    body = head + (text if len(text) > 2 else []) + ['', '## Noise floor (A/A: the base against itself)', '', '| program | mode | metric | second copy vs first, median [95%] | width | |', '|---|---|---|---|---:|---|'] + noise
    with open(out + '/report.md', 'w') as f:
        f.write('\n'.join(body) + '\n')
    print('\n'.join(body))

def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('--out', required=True)
    p.add_argument('--arm', action='append', default=[])
    p.add_argument('--program', action='append', default=[])
    p.add_argument('--rounds', type=int, default=10)
    p.add_argument('--warmup', type=int, default=60)
    p.add_argument('--iterations', type=int, default=40)
    p.add_argument('--gain', type=float, default=3)
    p.add_argument('--minutes', type=float, default=1e9, help='start no further round after this long')
    p.add_argument('--cpus', help='taskset list every process is pinned to')
    p.add_argument('--timeout', type=float, default=300)
    p.add_argument('--no-perf', action='store_true', help='times only')
    p.add_argument('--report-only', action='store_true')
    a = p.parse_args()
    out = os.path.abspath(a.out)
    os.makedirs(out, exist_ok=True)
    results = out + '/results.jsonl'
    if a.report_only:
        rows = [json.loads(l) for l in open(results)]
        return report(out, rows, rows[0]['base'], a.gain)
    arms = []
    for spec in a.arm:
        name, rest = spec.split('=', 1)
        parts = [x.strip() for x in rest.split(';') if x.strip()]
        arm = {'name': name, 'tree': parts[0], 'args': [], 'env': {}}
        for x in parts[1:]:
            if x.startswith('--'):
                arm['args'] += x.split(None, 1)
            else:
                k, v = x.split('=', 1)
                arm['env'][k] = v
        arms.append(arm)
    if not arms or not a.program:
        p.error('at least one --arm and one --program')
    base = arms[0]['name']
    arms.insert(1, dict(arms[0], name=base + '-again'))
    builds = {}
    for arm in arms:
        tree = os.path.abspath(arm['tree'])
        if tree not in builds:
            builds[tree] = build(tree, f'{out}/build-{len(builds)}')
        arm['dll'] = builds[tree]
    run = time.strftime('%Y%m%dT%H%M%SZ', time.gmtime())
    programs = [os.path.abspath(x) for x in a.program]
    with open(out + '/NOISE.md', 'a') as f:
        f.write(f'# Noise rule of run {run}, written before its first timed process\n\n'
                f'- Machine: {machine()}; load {load()}; pinned to {a.cpus or "nothing"}.\n'
                f'- Arms: {", ".join(x["name"] for x in arms)}; `{base}-again` is the same binary and switches as `{base}` (A/A).\n'
                f'- Each round runs every arm once per program and mode, order rotated by round and reversed on odd rounds.\n'
                f'- {a.rounds} rounds (no further one after {a.minutes:g} minutes); warm-up {a.warmup} iterations, then {a.iterations} counted.\n'
                f'- Instructions and cycles are user-space counts of the whole process over the counted part, all its threads.\n'
                f'- Savings are paired per round against the mean of the two base copies; median and 95% bootstrap interval.\n'
                f'- Smallest gain that counts: {a.gain:g}%. An interval holding both zero and that gain is "can\'t tell", never "no gain".\n'
                f'- Where the A/A interval is as wide as that gain, or centred more than 1% off, only a saving or loss wholly beyond the gain plus the farthest end of the A/A counts.\n\n')
    start = time.time()
    with open(results, 'a') as f, tempfile.TemporaryDirectory(dir=out) as scratch:
        for n in range(a.rounds):
            if (time.time() - start) / 60 > a.minutes:
                break
            order = arms[n % len(arms):] + arms[:n % len(arms)]
            if n % 2:
                order.reverse()
            for program in programs:
                for mode in ('warm', 'first'):
                    for arm in order:
                        try:
                            row = one(arm['dll'], arm, program, mode, a, scratch)
                        except subprocess.TimeoutExpired:
                            row = {'error': 'timeout'}
                        row.update(run=run, round=n, arm=arm['name'], base=base, program=os.path.basename(program), mode=mode, load=load()[:1])
                        f.write(json.dumps(row) + '\n')
                        f.flush()
            print(f'round {n + 1}/{a.rounds}, load {load()}', file=sys.stderr, flush=True)
    with open(out + '/NOISE.md', 'a') as f:
        f.write(f'Run {run} ended after {(time.time() - start) / 60:.1f} minutes; load {load()}.\n\n')
    report(out, [json.loads(l) for l in open(results)], base, a.gain)

if __name__ == '__main__':
    main()
