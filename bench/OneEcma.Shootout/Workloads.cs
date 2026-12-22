using System.Text;

namespace RecursiveAI.OneEcma.Shootout;

/// <summary>
/// The workloads. Each is one plain script, assembled from fetched inputs (see <c>tools/bench-inputs/fetch.sh</c>) and the drivers in
/// <c>workloads/</c>, so every engine and Node run exactly the same text.
/// </summary>
internal sealed record Workload(string Name, string Group, Func<string, string> Build);

internal static class Workloads
{
    private const string OctaneDir = "octane-570ad1c";

    private static readonly string Here = Path.Combine(AppContext.BaseDirectory, "workloads");

    internal static readonly Workload[] All =
    [
        Octane("richards"),
        Octane("deltablue"),
        Octane("crypto"),
        Octane("raytrace"),
        Octane("earley-boyer"),
        Octane("regexp"),
        Octane("splay"),
        Octane("navier-stokes"),
        Octane("pdfjs"),
        Octane("mandreel"),
        Octane("gameboy", "gbemu-part1", "gbemu-part2"),
        Octane("code-load"),
        Octane("box2d"),
        Octane("zlib", "zlib", "zlib-data"),
        Octane("typescript", "typescript", "typescript-input", "typescript-compiler"),

        Npm("lodash", d => [File(d, "lodash-4.18.1/lodash.js"), Driver("lodash.js")]),
        Npm("moment", d => [File(d, "moment-2.31.0/min/moment.min.js"), Driver("moment.js")]),
        Npm("date-fns", d => ["var window = globalThis, console = { log: function () {}, warn: function () {}, error: function () {} };", File(d, "date-fns-4.4.0/cdn.min.js"), Driver("date-fns.js")]),
        Npm("d3", d => [File(d, "d3-7.9.2/dist/d3.min.js"), Driver("d3.js")]),
        Npm("three-math", d => [ExportsAsObject(File(d, "three-0.188.0/build/three.core.js"), "THREE"), Driver("three.js")]),
        Npm("mathjs", d => [File(d, "mathjs-15.3.0/lib/browser/math.js"), Driver("mathjs.js")]),
        Npm("marked", d => [File(d, "marked-18.4.2/lib/marked.umd.js"), Driver("marked.js")]),
        Npm("highlight", d => [File(d, "cdn-assets-11.13.0/highlight.min.js"), Driver("highlight.js")]),
        Npm("preact-dom", d => [Driver("dom.js"), ExportsAsObject(File(d, "preact-11.0.2/dist/preact.mjs"), "preact"), Driver("preact.js")]),
        Npm("vue", d => [Driver("dom.js"), File(d, "vue-3.5.48/dist/vue.runtime.global.prod.js"), Driver("vue.js")]),
        Npm("react-client", d =>
        [
            Driver("dom.js"),
            Modules(d,
                ("react", "react-19.3.1/cjs/react.production.js"),
                ("scheduler", "scheduler-0.28.0/cjs/scheduler.production.js"),
                ("react-dom", "react-dom-19.3.1/cjs/react-dom.production.js"),
                ("react-dom/client", "react-dom-19.3.1/cjs/react-dom-client.production.js")),
            Driver("react-client.js"),
        ]),
        Npm("react-ssr", d =>
        [
            Modules(d,
                ("react", "react-19.3.1/cjs/react.production.js"),
                ("react-dom", "react-dom-19.3.1/cjs/react-dom.production.js"),
                ("react-dom/server", "react-dom-19.3.1/cjs/react-dom-server-legacy.browser.production.js")),
            "var React = require('react'), ReactDOMServer = require('react-dom/server');",
            Driver("react-ssr-app.js"),
            Driver("react-ssr.js"),
        ]),
        Npm("data-grid", _ => [Driver("dom.js"), Driver("data-grid.js")]),

        Es("air", [.. new[] { "symbols", "tmp_base", "arg", "basic_block", "code", "frequented_block", "inst", "opcode", "reg", "stack_slot", "tmp", "util", "custom", "liveness", "insertion_set", "allocate_stack", "payload-gbemu-executeIteration", "payload-imaging-gaussian-blur-gaussianBlur", "payload-airjs-ACLj8C", "payload-typescript-scanIdentifier", "benchmark" }.Select(f => $"ARES-6/Air/{f}.js")]),
        Es("basic", [.. new[] { "ast", "basic", "caseless_map", "lexer", "number", "parser", "random", "state", "benchmark" }.Select(f => $"ARES-6/Basic/{f}.js")]),
        Es("ml", "ARES-6/ML/index.js", "ARES-6/ML/benchmark.js"),
        Es("hash-map", "hash-map/hash-map.js"),
        Es("private-fields", "raytrace-private-class-fields/raytrace-private-class-fields.js"),
        Es("lazy-collections", "lazy-collections/lazy-collections.js"),
        Es("async-fs", "async-fs/async-file-system.js"),

        Load("echarts", "echarts-6.1.0/dist/echarts.min.js"),
        Load("plotly", "plotly.js-dist-min-4.3.1/plotly.min.js"),
        Load("babylonjs", "babylonjs-9.40.0/babylon.js"),
        Load("typescript-lib", "typescript-5.9.3/lib/typescript.js"),
    ];

    /// <summary>One programme of the JetStream suite: a <c>Benchmark</c> class whose iterations may be asynchronous.</summary>
    private static Workload Es(string name, params string[] files) => new(name, "es", d =>
        Join([.. files.Select(f => File(d, "jetstream-19027eb/" + f)), Driver("jetstream.js")]));

    private static Workload Load(string name, string file) => new(name, "load", d =>
        Join([Driver("page.js"), File(d, file), "function __run() { return 'ok'; }"]));

    /// <summary>One workload per subdirectory of <paramref name="root"/>: a list of the page's script files, after the environment stand-in.</summary>
    internal static IEnumerable<Workload> Sites(string root)
    {
        if (root.Length == 0)
        {
            return [];
        }

        return Directory.GetDirectories(Path.GetFullPath(root)).Order(StringComparer.Ordinal).Select(dir => new Workload(
            Path.GetFileName(dir), "site",
            _ => string.Join("\n", new[] { Path.Combine(Here, "page.js") }.Concat(Directory.GetFiles(dir, "*.js").Order(StringComparer.Ordinal)))));
    }

    private static Workload Octane(string name, params string[] files) => new(name, "octane", d =>
    {
        var parts = new List<string> { File(d, OctaneDir + "/base.js") };
        foreach (string f in files.Length == 0 ? [name] : files)
        {
            parts.Add(File(d, $"{OctaneDir}/{f}.js"));
        }

        parts.Add(Driver("octane.js"));
        return Join(parts);
    });

    private static Workload Npm(string name, Func<string, string[]> parts) => new(name, "npm", d => Join(parts(d)));

    private static string Join(IEnumerable<string> parts) => string.Join("\n;\n", parts);

    private static string File(string inputs, string relative) => System.IO.File.ReadAllText(Path.Combine(inputs, relative));

    private static string Driver(string name) => System.IO.File.ReadAllText(Path.Combine(Here, name));

    /// <summary>Published CommonJS files behind a minimal loader that stands in for <c>require</c>, so they run untouched.</summary>
    private static string Modules(string inputs, params (string Name, string File)[] modules)
    {
        var s = new StringBuilder("var __cache = {}, __defs = {};\n");
        foreach ((string name, string file) in modules)
        {
            s.Append("__defs['").Append(name).Append("'] = function (module, exports, require) {\n").Append(File(inputs, file)).Append("\n};\n");
        }

        return s.Append(
            "function require(name) { var m = __cache[name]; if (m) return m.exports; m = __cache[name] = { exports: {} }; __defs[name].call(m.exports, m, m.exports, require); return m.exports; }\n").ToString();
    }

    /// <summary>A dependency-free module's trailing export list becomes an object so that it runs as a plain script.</summary>
    private static string ExportsAsObject(string text, string name)
    {
        int e = text.LastIndexOf("export", StringComparison.Ordinal);
        int open = text.IndexOf('{', e);
        int close = text.IndexOf('}', open);
        var members = new List<string>();
        foreach (string item in text[(open + 1)..close].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] p = item.Split(" as ", StringSplitOptions.TrimEntries);
            members.Add(p.Length == 2 ? p[1] + ":" + p[0] : p[0] + ":" + p[0]);
        }

        return text[..e] + "var " + name + " = {" + string.Join(",", members) + "};\n";
    }
}
