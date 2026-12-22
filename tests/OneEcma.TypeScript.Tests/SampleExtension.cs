using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// A small plug-in that exercises every extension point: a host with an <c>Entity</c> base class whose subclasses own their fields,
/// forbid private names, have their fields stored by the host and have their methods tracked; two doc markers; a few extra
/// globals; and a browser client for modules under web/.
/// </summary>
internal sealed class SampleExtension : TypeScriptExtension
{
    public static SampleExtension Instance { get; } = new();

    public const string BaseClass = "Entity";

    public override HostApiSet HostApis => HostApiSet.Console | HostApiSet.Timers | HostApiSet.StructuredClone;

    public override string GlobalDeclarations => """
        /** Writes values to the output. */
        declare function print(...values: unknown[]): void;
        /** Resolves after the given milliseconds. */
        declare function sleep(ms: number): Promise<void>;
        declare function transient(value: any, context: DecoratorContext): void;
        declare function topic(...docs: unknown[]): (value: any, context: DecoratorContext) => void;
        declare class Entity {
          readonly id: string;
          readonly parent: Entity | undefined;
        }
        declare class EntityMap<T extends Entity> {
          readonly size: number;
          get(key: string): T | undefined;
          values(): T[];
          add(key: string, initial?: Partial<T>): T;
        }
        """;

    public override bool IsBrowserModule(string path) =>
        path.StartsWith("web/", StringComparison.Ordinal) && path.EndsWith(".ts", StringComparison.Ordinal) && !path.EndsWith(".d.ts", StringComparison.Ordinal);

    public override string BrowserDeclarations => """
        interface AppClient { subscribe(fn: (u: { state: any }) => void, onError?: (e: Error) => void): () => void; call(method: string, ...args: unknown[]): Promise<any>; }
        declare var app: AppClient;
        """;

    public override IReadOnlyCollection<string> LinkMarkers => ["topic"];

    public override IReadOnlyCollection<string> TransientMarkers => ["transient"];

    public override bool HasOwnedFields(TypeSymbol cls) => cls.Extends(BaseClass);

    public override ExtensionDiagnostic OwnedFieldWrite(string member, TypeSymbol owner, bool through) => new(
        "EN0001", $"Cannot {(through ? "modify" : "assign to")} '{member}' of '{owner.Declaration.Name}' from outside the class.");

    public override void CheckClass(ClassCheckContext context)
    {
        if (context.BaseClass?.Extends(BaseClass) != true)
        {
            return;
        }

        foreach (var member in context.Node.Members)
        {
            var name = member switch { PropertyDeclaration p => p.Name, MethodDeclaration m => m.Name, AccessorDeclaration a => a.Name, _ => null };
            if (name is PrivateIdentifier hidden)
            {
                context.Report("EN0002", $"Private names (#{hidden.Name}) are not allowed in entities.", hidden);
            }
        }
    }

    public override ClassInstrumentation? Instrument(TypeSymbol cls) => IsEntity(cls)
        ? new ClassInstrumentation { TracksActivations = true, HostStoredFields = (field, initializer) => !CreatesChild(field, initializer) }
        : null;

    private static bool IsEntity(TypeSymbol? cls) =>
        cls is { Kind: TypeKind.Class } && cls.Declaration.Name != BaseClass && cls.Extends(BaseClass);

    // `new Child()` and `new EntityMap<T>()` are created by the host itself, so they have no default to hand over.
    private static bool CreatesChild(MemberSymbol? field, Expression initializer) =>
        initializer is NewExpression && field is not null && (IsEntity(field.Type) || field.Type.Declaration is { Name: "EntityMap", ModulePath: "lib" });
}
