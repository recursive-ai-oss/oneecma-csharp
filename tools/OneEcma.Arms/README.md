# Measuring arms of the engine

```
tools/OneEcma.Arms/arms.py --out /some/dir --program app.js --arm stock=../base-checkout --arm new=. --cpus 0-7
```

Each program defines `__run()` (one iteration, returning a string, or `"async"` with the string left in `__out`) and may define
`__check()`. The first arm is the base and runs twice in every round, which shows the noise. The report has instructions, cycles
and time, warm and first run, with the median and 95% interval of each arm's saving, and says "can't tell" where the interval
allows both nothing and a gain that counts (`--gain`, percent). `NOISE.md`, written before timing starts, states the rule.

An arm can switch things in the engine of its checkout: `name=TREE;--set Namespace.Type.StaticField=value`,
`name=TREE;--opt Backend=Namespace.Type,Threshold=1000` (the optimizing tier), `name=TREE;DOTNET_TieredPGO=0`.

Needs the .NET SDK and Python 3. On Linux it counts with `perf stat` (`kernel.perf_event_paranoid` at 2 or lower). Without it
(`--no-perf`, and on Windows and macOS) each process reads its own counters over the same part: processor time everywhere,
cycles on Windows and macOS, instructions on macOS.
