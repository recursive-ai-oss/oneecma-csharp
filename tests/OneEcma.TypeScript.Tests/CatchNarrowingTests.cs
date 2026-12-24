namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class CatchNarrowingTests
{
    [Theory]
    [InlineData("function f(x: string | null) { if (x === null) return; try { JSON.parse(x); } catch { x.length; } x.length; }")]
    [InlineData("function f(x: string | null) { if (x !== null) { try { JSON.parse(x); } catch (e) { x.length; } finally { x.length; } } }")]
    [InlineData("function f(q: { id: number }[]) { let job: { id: number } | undefined; while ((job = q.shift())) { let n; try { n = job.id; } catch (e) { n = job.id; } job.id.toFixed(n); } }")]
    [InlineData("function f() { let x: string | null = 'a'; try { x = 'b'; } catch { x.length; } x.length; }")]
    [InlineData("function f(o: { a?: string }) { if (!o.a) return; try { o.a.trim(); } catch { o.a.trim(); } }")]
    [InlineData("function f(x: string | number) { if (typeof x !== 'string') return; try { x = x.trim(); x.length; } catch { x.length; } }")]
    public void What_the_try_block_cannot_change_stays_known(string src) => C.Clean(src);

    [Theory]
    [InlineData("function f() { let x: string | null = 'a';\ntry { x = null; JSON.parse(''); x = 'b'; } catch {\nx.length; } }", "TS18047", 3)]
    [InlineData("function f(x: string | null) { if (x === null) return;\ntry { [1].map(n => n); x = null; } catch { }\nx.length; }", "TS18047", 3)]
    [InlineData("function f(o: { a?: string }) { if (!o.a) return;\ntry { o.a = undefined; JSON.parse(''); o.a = 'b'; } catch {\no.a.trim(); } }", "TS18048", 3)]
    [InlineData("function f(x: string | null, c: number) { if (x === null) return;\ntry { switch (c) { case 1: x = null; break; } JSON.parse(''); } catch {\nx.length; } }", "TS18047", 3)]
    [InlineData("function f(x: { n: number } | null) { if (!x) return;\ntry { try { x = null; } finally { } } catch {\nx.n; } }", "TS18047", 3)]
    public void What_the_try_block_may_have_changed_is_not_assumed(string src, string code, int line) => C.Fails(src, code, line);
}
