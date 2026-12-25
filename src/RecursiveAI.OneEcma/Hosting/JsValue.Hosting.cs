using System.Numerics;

namespace RecursiveAI.OneEcma;

public partial struct JsValue
{
    /// <summary>The boolean. Only meaningful when <see cref="IsBoolean"/>; any other value gives false.</summary>
    public readonly bool AsBoolean => IsTrue;

    /// <summary>The BigInt. Only meaningful when <see cref="IsBigInt"/>; any other value throws <see cref="InvalidCastException"/>.</summary>
    public readonly BigInteger AsBigInt => (BigInteger)(Ref ?? throw new InvalidCastException("The value is not a BigInt."));

    /// <summary>The symbol. Only meaningful when <see cref="IsSymbol"/>; any other value throws <see cref="InvalidCastException"/>.</summary>
    public readonly JsSymbol AsSymbol => (JsSymbol)(Ref ?? throw new InvalidCastException("The value is not a symbol."));
}
