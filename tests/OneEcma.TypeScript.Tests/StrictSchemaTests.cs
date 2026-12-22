using System.Text.Json.Nodes;
using RecursiveAI.OneEcma.TypeScript.Schema;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class StrictSchemaTests
{
    private static StrictSchema Strict(string src, string name)
    {
        var r = C.Cell(src);
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
        var d = r.Declarations.First(x => x.Name == name);
        return JsonSchema.FromStrict(d.IsTypeOnly || d.Keyword == "type" ? d.Type : (d.Type.InstanceType ?? d.Type));
    }

    private static string[] Names(JsonNode? a) => a!.AsArray().Select(x => (string)x!).ToArray();

    [Fact]
    public void Every_property_is_required_optional_ones_are_nullable_and_objects_are_closed()
    {
        var s = Strict("""
            interface Review {
              /** The file path. */
              path: string;
              line?: number;
              note: string | undefined;
              maybe: string | null;
              meta: { score?: number };
            }
            """, "Review");

        Assert.False(s.Wrapped);
        var o = s.Schema;
        Assert.Equal(["path", "line", "note", "maybe", "meta"], Names(o["required"]));
        Assert.False(o["additionalProperties"]!.GetValue<bool>());
        var props = o["properties"]!.AsObject();
        Assert.Equal("The file path.", (string?)props["path"]!["description"]);
        Assert.Equal("{\"anyOf\":[{\"type\":\"number\"},{\"type\":\"null\"}]}", props["line"]!.ToJsonString());
        Assert.Equal("{\"anyOf\":[{\"type\":\"string\"},{\"type\":\"null\"}]}", props["note"]!.ToJsonString());
        var maybe = props["maybe"]!["anyOf"]!.AsArray();   // already `string | null`: null is not added a second time
        Assert.Equal(["null", "string"], maybe.Select(x => (string)x!["type"]!).Order());
        var meta = props["meta"]!;
        Assert.Equal(["score"], Names(meta["required"]));
        Assert.False(meta["additionalProperties"]!.GetValue<bool>());
    }

    [Fact]
    public void Literals_become_enums_and_no_rejected_keyword_appears()
    {
        var s = Strict("""
            interface Job { kind: "build"; level: 3; on: true; mode: "a" | "b"; ids: Set<string>; when: Date; owner: Owner & { id: number } }
            interface Owner { name: string }
            """, "Job");

        var json = s.Schema.ToJsonString();
        foreach (var bad in new[] { "\"const\"", "\"not\"", "\"allOf\"", "\"if\"", "\"uniqueItems\"", "\"prefixItems\"", "\"minItems\"", "\"maxItems\"", "\"minimum\"", "\"minLength\"" })
            Assert.DoesNotContain(bad, json);
        var props = s.Schema["properties"]!.AsObject();
        Assert.Equal("{\"type\":\"string\",\"enum\":[\"build\"]}", props["kind"]!.ToJsonString());
        Assert.Equal("{\"type\":\"number\",\"enum\":[3]}", props["level"]!.ToJsonString());
        Assert.Equal("{\"type\":\"boolean\",\"enum\":[true]}", props["on"]!.ToJsonString());
        Assert.Equal("array", (string?)props["ids"]!["type"]);
        Assert.Equal("date-time", (string?)props["when"]!["format"]);
        Assert.Equal(["name", "id"], Names(props["owner"]!["required"]));
    }

    [Fact]
    public void A_root_that_is_not_an_object_is_wrapped_as_value()
    {
        var s = Strict("type Names = string[];", "Names");
        Assert.True(s.Wrapped);
        Assert.Equal("object", (string?)s.Schema["type"]);
        Assert.Equal(["value"], Names(s.Schema["required"]));
        Assert.Equal("array", (string?)s.Schema["properties"]!["value"]!["type"]);

        var u = Strict("interface A { a: string } interface B { b: number } type AB = A | B;", "AB");
        Assert.True(u.Wrapped);
        Assert.NotNull(u.Schema["properties"]!["value"]!["anyOf"]);
    }

    [Fact]
    public void Recursive_types_keep_their_defs_at_the_root()
    {
        var s = Strict("interface Node { name: string; kids?: Node[] }", "Node");
        Assert.True(s.Wrapped);   // a recursive root is a $ref, and the providers want an object at the root
        var node = s.Schema["$defs"]!.AsObject().Single().Value!;
        Assert.Equal(["name", "kids"], Names(node["required"]));
        Assert.False(node["additionalProperties"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("type T = [string, number];", "T")]
    [InlineData("type T = Record<string, number>;", "T")]
    [InlineData("interface T { x: unknown }", "T")]
    [InlineData("interface T { x: any }", "T")]
    public void A_type_with_no_strict_form_throws_NotSupported(string src, string name) =>
        Assert.Throws<NotSupportedException>(() => Strict(src, name));

    [Fact]
    public void The_plain_schema_is_unchanged()
    {
        var r = C.Cell("interface P { a: string; b?: number; k: \"x\" }");
        var p = r.Declarations.First(x => x.Name == "P");
        var plain = JsonSchema.From(p.Type);
        Assert.Equal(["a", "k"], Names(plain["required"]));
        Assert.Equal("x", (string?)plain["properties"]!["k"]!["const"]);
    }
}
