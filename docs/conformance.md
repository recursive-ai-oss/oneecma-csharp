# What is supported, and conformance

## What is supported

- The current ECMA-262 draft, which includes ES2026 (the 17th edition): strict and sloppy mode, modules and dynamic import, generators, async functions and async generators, classes with private members, BigInt, `Proxy` and `Reflect`, typed arrays, `Atomics` and shared memory, `Date`, iterator helpers and Annex B, plus the next-edition features: Temporal (every type and every ECMA-402 calendar), explicit resource management (`using`, `await using`, `DisposableStack`, `AsyncDisposableStack`, `SuppressedError`), iterator chunks, windows, `includes`, `join`, `Iterator.zip` and `zipKeyed`, and `Atomics.pause`.
- Its own backtracking RegExp engine with the `u` and `v` flags, lookbehind, named groups and Unicode properties; every backtracking step is charged to the fuel limit.
- Source maps (ECMA-426): reports about minified or generated code point at the original source.
- Intl (ECMA-402) for every locale in CLDR 48.0, with every ECMA-402 calendar and numbering system, collation tailorings, and dictionary word segmentation for Thai, Lao, Khmer, Myanmar, Chinese and Japanese, generated from CLDR 48.0 and Unicode 17.0.0. Locale data is embedded and loaded per locale on first use. A locale CLDR does not have falls back to the default locale ([docs/locale-data.md](locale-data.md)).

## Conformance

Results on the [test262](https://github.com/tc39/test262) suite pinned in `tools/test262/pin.txt`, run by `tools/OneEcma.Test262` in strict and sloppy variants, with the same counts in both execution modes (fast and friendly). No failure is documented or excused: `tools/test262/documented-engine.txt` is empty.

| Directory | Pass | Fail | Documented failures |
|---|---:|---:|---:|
| `language` | 23,194 | 0 | 0 |
| `built-ins` | 23,565 | 0 | 0 |
| `annexB` | 1,060 | 0 | 0 |
| `intl402` | 3,305 | 0 | 0 |
| **Total** | **51,124** | **0** | **0** |

Temporal and the other next-edition features are in scope. The 892 skipped tests belong to proposals below stage 4 (`ShadowRealm`, decorators, source-phase and deferred imports and others), each listed with its reason in `tools/test262/scope.txt`.

Speed against Jint, including lodash, preact and a React server render checked byte for byte against Node, is in [docs/benchmarks.md](benchmarks.md).

`err.message` and `err.stack` are compared with Node on a differential corpus ([docs/stack-traces.md](stack-traces.md)).
