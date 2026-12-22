namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class EverydayProgramTests
{
    [Fact]
    public void A_typical_agent_cell_typechecks()
    {
        C.Clean("""
            interface Release { version: string; date: Date; notes?: string[]; }
            type Status = "idle" | "building" | "failed";
            class Library {
              status: Status = "idle";
              releases: Release[] = [];
              constructor(public readonly name: string) {}
              addRelease(r: Release): void { this.releases.push(r); this.status = "idle"; }
              latest(): Release | undefined { return this.releases[this.releases.length - 1]; }
              get summary(): string {
                const l = this.latest();
                return l ? `${this.name}@${l.version}` : this.name;
              }
            }
            const libs = new Map<string, Library>();
            for (const n of ["parser", "printer"]) libs.set(n, new Library(n));
            const byStatus: Record<Status, Library[]> = { idle: [], building: [], failed: [] };
            for (const lib of libs.values()) byStatus[lib.status].push(lib);
            const names = [...libs.values()].map(l => l.name).sort((a, b) => a.localeCompare(b));
            const counts = Object.fromEntries(Object.entries(byStatus).map(([k, v]) => [k, v.length]));
            async function fetchAll(urls: string[]): Promise<Map<string, number>> {
              const out = new Map<string, number>();
              await Promise.all(urls.map(async u => { out.set(u, u.length); }));
              return out;
            }
            function group<T, K extends string>(xs: T[], key: (x: T) => K): Record<K, T[]> {
              const r = {} as Record<K, T[]>;
              for (const x of xs) { (r[key(x)] ??= []).push(x); }
              return r;
            }
            const g = group(names, n => n.length > 5 ? "long" : "short");
            try { await fetchAll(["a"]); } catch (e) { print(e instanceof Error ? e.message : String(e)); }
            const total = names.reduce((s, n) => s + n.length, 0);
            print(total, g.long?.length ?? 0, libs.get("x")?.summary ?? "none");
            """);
    }

    [Fact]
    public void Common_mistakes_in_such_a_cell_are_found_with_lines()
    {
        C.Fails("class L { releases: string[] = []; }\nconst l = new L();\nl.releases.push(1);", "TS2345", 3);
        C.Fails("const m = new Map<string, number>();\nconst v: number = m.get(\"a\");", "TS2322", 2);
        C.Fails("const xs = [1, 2];\nxs.forEach(x => x.toUpperCase());", "TS2339", 2);
        C.Fails("async function f() { return 1; }\nconst n = f() + 1;", "TS2365", 2);
    }
}
