using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class DocsAndDecoratorTests
{
    [Fact]
    public void Jsdoc_attaches_to_each_declaration_kind()
    {
        var f = T.Ok("""
            /** A class. */
            export class A {
              /** A field. */
              x = 1;
              /**
               * A method.
               * @param n the n
               */
              m(n: number) {}
              /** A getter. */
              get g() { return 1; }
              /** Ctor. */
              constructor() {}
            }
            /** An interface. */
            interface I {
              /** Prop sig. */
              a: string;
              /** Method sig. */
              m(): void;
            }
            /** An alias. */
            type T = string;
            /** A function. */
            function fn() {}
            /** A variable. */
            const v = 1;
            /** An enum. */
            enum E { /** Member A. */ A }
            // not a doc
            /* not a doc either */
            const plain = 1;
            """);
        var cls = f.First<ClassDeclaration>();
        Assert.Equal("A class.", cls.JsDoc!.Summary);
        Assert.Equal("A field.", cls.Members.OfType<PropertyDeclaration>().Single().JsDoc!.Summary);
        var m = cls.Members.OfType<MethodDeclaration>().Single();
        Assert.Equal("A method.", m.JsDoc!.Summary);
        Assert.Equal("n", m.JsDoc.Tag("param")!.ParamName);
        Assert.Equal("the n", m.JsDoc.Tag("param")!.Text);
        Assert.Equal("A getter.", cls.Members.OfType<AccessorDeclaration>().Single().JsDoc!.Summary);
        Assert.Equal("Ctor.", cls.Members.OfType<ConstructorDeclaration>().Single().JsDoc!.Summary);
        var iface = f.First<InterfaceDeclaration>();
        Assert.Equal("An interface.", iface.JsDoc!.Summary);
        Assert.Equal("Prop sig.", iface.Members.OfType<PropertySignature>().Single().JsDoc!.Summary);
        Assert.Equal("Method sig.", iface.Members.OfType<MethodSignature>().Single().JsDoc!.Summary);
        Assert.Equal("An alias.", f.First<TypeAliasDeclaration>().JsDoc!.Summary);
        Assert.Equal("A function.", f.First<FunctionDeclaration>().JsDoc!.Summary);
        var vars = f.Statements.OfType<VariableStatement>().ToList();
        Assert.Equal("A variable.", vars[0].JsDoc!.Summary);
        Assert.Null(vars[1].JsDoc);
        var en = f.First<EnumDeclaration>();
        Assert.Equal("An enum.", en.JsDoc!.Summary);
        Assert.Equal("Member A.", en.Members[0].JsDoc!.Summary);
    }

    [Fact]
    public void Jsdoc_is_found_before_decorators_and_modifiers()
    {
        var f = T.Ok("/** Doc. */\n@transient\nexport class A {\n  /** Field doc. */\n  @transient private readonly x = 1;\n}");
        var c = f.First<ClassDeclaration>();
        Assert.Equal("Doc.", c.JsDoc!.Summary);
        Assert.True(c.IsExported);
        Assert.Equal("Field doc.", c.Members.OfType<PropertyDeclaration>().Single().JsDoc!.Summary);
    }

    [Fact]
    public void Multiline_jsdoc_is_cleaned_and_tags_are_split()
    {
        var f = T.Ok("/**\n * Line one.\n * Line two.\n *\n * @topic StreamPolicy\n * @returns {Promise<void>} when done\n *   across lines\n */\nfunction f() {}");
        var d = f.First<FunctionDeclaration>().JsDoc!;
        Assert.Equal("Line one.\nLine two.", d.Summary);
        Assert.Equal("StreamPolicy", d.Tag("topic")!.Text);
        var r = d.Tag("returns")!;
        Assert.Equal("Promise<void>", r.TypeText);
        Assert.StartsWith("when done", r.Text);
        Assert.Contains("across lines", r.Text);
    }

    [Fact]
    public void Transient_and_concept_decorators_are_captured()
    {
        var f = T.Ok("""
            class A {
              @transient
              private buildTimers = new Map<string, number>();
              @topic(StreamPolicyDoc)
              startBuild(lib: Library): void {}
              @topic(One) @topic(Two) @transient both = 1;
              @a.b.c(1, 2) qualified = 1;
            }
            @topic(ClassDoc)
            export class B {}
            """);
        var a = f.First<ClassDeclaration>();
        var timers = a.Members.OfType<PropertyDeclaration>().First();
        var eph = Assert.Single(timers.Decorators);
        Assert.Equal("transient", eph.Name);
        Assert.False(eph.IsCall);
        Assert.Equal((2, 3), (eph.Span.Line, eph.Span.Column));
        var start = a.Members.OfType<MethodDeclaration>().Single();
        var topic = Assert.Single(start.Decorators);
        Assert.Equal("topic", topic.Name);
        Assert.True(topic.IsCall);
        Assert.Equal("StreamPolicyDoc", Assert.IsType<Identifier>(Assert.Single(topic.Arguments)).Name);
        var both = a.Members.OfType<PropertyDeclaration>().First(p => p.Name is Identifier { Name: "both" });
        Assert.Equal(["topic", "topic", "transient"], both.Decorators.Select(d => d.Name));
        var q = a.Members.OfType<PropertyDeclaration>().First(p => p.Name is Identifier { Name: "qualified" });
        Assert.Equal("a.b.c", q.Decorators[0].Name);
        Assert.Equal(2, q.Decorators[0].Arguments.Count);
        var b = f.Statements.OfType<ClassDeclaration>().Last();
        Assert.Equal("topic", Assert.Single(b.Decorators).Name);
        Assert.True(b.IsExported);
    }

    [Fact]
    public void Decorators_after_export_are_captured_too()
    {
        var f = T.Ok("export @transient class A {}");
        Assert.Equal("transient", Assert.Single(f.First<ClassDeclaration>().Decorators).Name);
    }
}
