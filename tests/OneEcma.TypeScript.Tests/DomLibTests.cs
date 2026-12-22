using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Modules under web/ (browser bundles) see ambient DOM declarations; server modules and cells do not.</summary>
public sealed class DomLibTests
{
    private const string App = """
        const out = document.getElementById("count") as HTMLElement;
        const input = document.querySelector<HTMLInputElement>("#step");
        const rows = document.querySelectorAll("li");
        rows.forEach((r) => r.classList.add("x"));
        for (const r of rows) r.textContent = "row";
        function render(n: number): void { out.textContent = String(n); out.style.color = "red"; out.dataset.n = String(n); }
        document.getElementById("add")!.addEventListener("click", () => app.call("add", Number(input?.value ?? 1)));
        app.subscribe((u) => render(u.state.count));
        class Tick extends HTMLElement { connectedCallback(): void { this.innerHTML = "<b>tick</b>"; } }
        customElements.define("x-tick", Tick);
        const g = globalThis as any;
        g.ready = true;
        window.addEventListener("resize", () => requestAnimationFrame(() => render(1)));
        const b = document.createElement("button");
        b.onclick = () => render(2); input!.oninput = () => render(3); input!.onchange = (e) => render(4);
        document.body.append(b, "text");
        const ac = new AudioContext(); const osc = ac.createOscillator(); osc.connect(ac.destination); ac.currentTime + 1;
        localStorage.setItem("k", "v"); navigator.vibrate(100); if (confirm("x")) alert("y"); performance.now();
        """;

    private const string Header = """
        declare const app: { subscribe(fn: (u: { state: any }) => void, onError?: (e: Error) => void): () => void; call(method: string, ...args: unknown[]): Promise<any> };
        declare const document: any;
        declare const window: any;

        """;

    private static List<string> Errors(string path, string src) =>
        [.. C.Program(new() { [path] = src }).Diagnostics.Where(d => d.Diagnostic.Severity == Severity.Error).Select(d => d.ToString())];

    [Fact]
    public void A_plain_app_module_typechecks_with_no_declare_header()
    {
        var errs = Errors("web/u1/app.ts", App);
        Assert.True(errs.Count == 0, string.Join("\n", errs));
    }

    [Fact]
    public void The_old_declare_header_still_works()
    {
        var errs = Errors("web/u1/app.ts", Header + "const el: any = document.getElementById('x'); el.textContent = 'a'; app.subscribe((u) => { window.last = u.state; });");
        Assert.True(errs.Count == 0, string.Join("\n", errs));
    }

    [Fact]
    public void Typed_dom_use_is_still_checked()
    {
        Assert.NotEmpty(Errors("web/u1/app.ts", "const i = document.querySelector<HTMLInputElement>('#a')!; const n: number = i.value;"));
    }

    [Fact]
    public void Server_modules_and_cells_get_no_dom()
    {
        Assert.Contains(Errors("tools/x.ts", "export const t = document.title;"), e => e.Contains("document"));
        Assert.Contains(Errors("appsy/x.ts", "export const t = document.title;"), e => e.Contains("document"));
        Assert.NotEmpty(C.Errors("document.title"));
    }

    [Fact]
    public void An_app_module_can_import_a_shared_module_that_has_no_dom()
    {
        var files = new Dictionary<string, string>
        {
            ["web/u1/app.ts"] = "import { fmt } from '../../lib/fmt.ts'; document.title = fmt(2);",
            ["lib/fmt.ts"] = "export function fmt(n: number): string { return String(n); }",
        };
        var errs = C.Program(files).Diagnostics.Where(d => d.Diagnostic.Severity == Severity.Error).Select(d => d.ToString()).ToList();
        Assert.True(errs.Count == 0, string.Join("\n", errs));
    }
}
