# What is supported, and conformance

## What is supported

- The current ECMA-262 draft, which includes ES2026 (the 17th edition): strict and sloppy mode, modules and dynamic import, generators, async functions and async generators, classes with private members, BigInt, `Proxy` and `Reflect`, typed arrays, `Atomics` and shared memory, `Date`, iterator helpers and Annex B, plus the next-edition features: Temporal (every type and every ECMA-402 calendar), explicit resource management (`using`, `await using`, `DisposableStack`, `AsyncDisposableStack`, `SuppressedError`), iterator chunks, windows, `includes`, `join`, `Iterator.zip` and `zipKeyed`, and `Atomics.pause`.
- Its own backtracking RegExp engine with the `u` and `v` flags, lookbehind, named groups and Unicode properties; every backtracking step is charged to the fuel limit.
- Source maps (ECMA-426): reports about minified or generated code point at the original source.
- Intl (ECMA-402) for every locale in CLDR 48.0, with every ECMA-402 calendar and numbering system, collation tailorings, and dictionary word segmentation for Thai, Lao, Khmer, Myanmar, Chinese and Japanese, generated from CLDR 48.0 and Unicode 17.0.0. Locale data is embedded and loaded per locale on first use. A locale CLDR does not have falls back to the default locale ([docs/locale-data.md](locale-data.md)).

## Conformance

Results on the [test262](https://github.com/tc39/test262) suite at commit `3bdf15a6` of 2026-12-20 (pinned in `tools/test262/pin.txt`), measured on 2026-12-24 with `tools/OneEcma.Test262` in strict and sloppy variants. The counts are test files, and are the same in fast mode, friendly mode and with every function compiled.

| Directory | Pass | Fail | Documented failures | Skipped |
|---|---:|---:|---:|---:|
| `language` | 23,461 | 0 | 0 | 526 |
| `built-ins` | 23,735 | 0 | 0 | 273 |
| `annexB` | 1,047 | 0 | 0 | 27 |
| `intl402` | 3,435 | 0 | 1 | 0 |
| **Total** | **51,678** | **0** | **1** | **826** |

The one documented failure, `intl402/Locale/prototype/getNumberingSystems/selected-outputs.js`, expects a change to ECMA-402 that is not merged (tc39/ecma402 pull request 1074): `NumberingSystemsOfLocale` returns one numbering system in the current draft.

The skipped tests belong to proposals below stage 4, each listed in `tools/test262/scope.txt`:

| Proposal | Skipped |
|---|---:|
| `import-defer` | 252 |
| `source-phase-imports` | 251 |
| `await-dictionary` | 89 |
| `immutable-arraybuffer` | 72 |
| `ShadowRealm` | 64 |
| `error-stack-accessor` | 35 |
| `legacy-regexp` | 26 |
| `decorators` | 24 |
| `regexp-buffer-boundaries` | 11 |
| `nonextensible-applies-to-private` | 2 |

Temporal and the other finished proposals of the next edition are in scope. The counts above cover the four directories that hold reviewed conformance tests; the suite's other two, `staging` (tests not yet reviewed, many ported from another engine's own suite) and `harness` (tests of the test helpers), are not part of them. Run once on the same day in fast mode: of their 1,606 files 1,589 pass, 10 are skipped by feature, 6 fail and one (`staging/sm/regress/regress-1507322-deep-weakmap.js`, a `WeakMap` chain of 99,999 entries) does not finish. Each of the seven is listed with its reason in `tools/test262/documented-engine.txt`: three ask for function `caller` or `arguments` behaviour that ECMA-262 does not define, three meet a resource limit and one is too slow.

Speed against Jint, including lodash, preact and a React server render checked byte for byte against Node, is in [docs/benchmarks.md](benchmarks.md).

`err.message` and `err.stack` are compared with Node on a differential corpus ([docs/stack-traces.md](stack-traces.md)).
