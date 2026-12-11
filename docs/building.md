# Building from source

Requires the .NET 10 SDK.

```sh
dotnet build OneEcma.slnx
dotnet test --solution OneEcma.slnx
dotnet pack src/RecursiveAI.OneEcma -c Release
dotnet publish tests/OneEcma.AotSmoke -c Release -r linux-x64   # NativeAOT/trim check; use your RID
```

Build output goes to `artifacts/` (ignored). Set `ONEECMA_ARTIFACTS` to redirect it.

| Path | Contents |
|---|---|
| `src/RecursiveAI.OneEcma` | the engine |
| `src/RecursiveAI.OneEcma.Generators` | the `[JsExport]` source generator (analyzer-only package) |
| `src/OneEcma.Cli` | the `oneecma` tool |
| `tests/` | unit tests, generator tests, the NativeAOT smoke app |
| `samples/` | a worked host example |
| `fuzz/`, `bench/` | fuzz targets and the BenchmarkDotNet suite (Jint is referenced only in `bench/`, as a comparison target) |
| `tools/` | the test262 runner, differentials against Node, data generators |
| `docs/` | behaviour documents |
