# Runtime guide: adding a built-in area

This is the contract for code under `Builtins/`. You can write a built-in area (a constructor, its prototype and its static functions) from this page and the spec alone, without reading the VM. Everything here is `internal` to `RecursiveAI.OneEcma` unless marked public.

**Frozen** means: do not change the shape of it. Additions that old code ignores are fine. A change that breaks a caller needs the maintainers of the core to agree first.

| Frozen | Not frozen |
|---|---|
| `JsValue` (public constructors `FromX`, predicates, `AsNumber`/`AsObject`/`AsString`), `PropertyKey`, `PropertyDescriptor`, `PropFlags`, the virtual internal methods of `JsObject`, `NativeFn`, `Realm.Fn/Method/Getter/Value/Ctor`, `Errors.Type/Range/Reference/Syntax/Make`, `Agent.Tick/Charge/Alloc/EnqueueJob`, `IJsHost`, `EngineLimits` | `Shape` internals, `Bytecode`, `Vm`, `Frame`, `Generators`, `Modules`, the `Realm` named intrinsic fields (new ones may be added) |

## Values

`JsValue` is a 16-byte readonly struct: an object reference plus 64 bits. Numbers never allocate. A value that needs no object (undefined, null, boolean, number, and the internal sentinels) has a null reference and keeps its kind in the 64 bits, so storing it costs the garbage collector nothing: a number is its double's bits XOR a NaN pattern that no computation produces, all-zero bits are undefined (so `default` and zeroed arrays are undefined), and a few small values stand for null, false, true and the sentinels. `FromNumber` turns into the ordinary NaN the NaN payloads that would collide with those, the same payloads with the sign bit set, and signalling NaNs, so raw bytes and host doubles cannot forge another kind, neither directly nor through arithmetic on the raw double. To store a value into a heap array on a hot path, `JsValue.Copy` lets the JIT skip the write barrier when there is no reference.

| Kind | Make | Test | Read |
|---|---|---|---|
| undefined | `default`, `JsValue.Undefined` | `IsUndefined` | |
| null | `JsValue.Null` | `IsNull`, `IsNullish` (undefined or null) | |
| boolean | `JsValue.True/False`, `FromBoolean` | `IsBoolean` | `Ops.ToBoolean(v)` |
| number | `FromNumber(double)` | `IsNumber` | `AsNumber` |
| string | `FromString(string)` | `IsString` | `AsString` (flattens a rope) |
| symbol | `FromSymbol(JsSymbol)` (internal) | `IsSymbol` | `(JsSymbol)v.Ref` |
| bigint | `FromBigInt(BigInteger)` | `IsBigInt` | `(BigInteger)v.Ref` |
| object | `FromObject(JsObject)` | `IsObject` | `AsObject`, `v.Ref as JsObject` |

`Tdz` and `Hole` are internal sentinels for uninitialised bindings and array holes; they never reach a built-in as an argument. A string may be a rope internally; always use `AsString`. Equality is SameValue (`==` on `JsValue`); use `Ops.SameValueZero`, `Ops.StrictEquals`, `Ops.LooseEquals` for the other spec comparisons.

Inside `Ops` (static, in `Runtime/Ops.cs`) you find the abstract operations by their spec names: `ToPrimitive`, `ToNumber`, `ToNumeric`, `ToIntegerOrInfinity`, `ToInt32`, `ToUint32`, `ToLength`, `ToIndex`, `ToStr` (ToString), `ToObject`, `ToPropertyKey`, `RequireObjectCoercible`, `IsCallable`, `IsConstructor`, `IsArray`, `LengthOfArrayLike`, `Call`, `Invoke`, `Construct`, `GetMethod`, `GetV`, `SetV`, `OrdinaryHasInstance`, `InstanceOf`, `SpeciesConstructor`, `OrdinaryCreateFromConstructor`, `GetPrototypeFromConstructor`, `ListFromArrayLike`, `CreateArray`, `CreateIterResult`, `GetIterator`, `IteratorStepValue`, `IteratorClose`, `IterableToList`. Each performs the observable steps in spec order, so calling it is the correct way to do "Let x be ? ToString(y)". `Ops.Arg(args, i)` is the argument or undefined.

## Properties and objects

`PropertyKey` is a string or a `JsSymbol`. A `string` converts implicitly (`obj.Get("length")`). Array indices are ordinary string keys in the API; `key.TryGetIndex(out uint)` recognises canonical indices.

`PropFlags`: `Writable`, `Enumerable`, `Configurable`, `Accessor`, with the combinations `None` (all false), `Default` (W+E+C, what `CreateDataProperty` makes), `Hidden` (W+C, not enumerable: the usual flags for built-in methods), `Configurable` alone (what `length` and `name` have).

`PropertyDescriptor` has `HasValue/Value`, `HasWritable/Writable`, `HasGet/Get`, `HasSet/Set`, `HasEnumerable/Enumerable`, `HasConfigurable/Configurable`, `IsAccessor`, and `PropertyDescriptor.Data(value, flags)`.

`JsObject` implements the ordinary internal methods of ECMA-262 10.1 as virtuals. Exotic objects override exactly the ones the spec says they override, and nothing else:

| Spec method | C# | Notes |
|---|---|---|
| [[GetPrototypeOf]] / [[SetPrototypeOf]] | `GetPrototypeOf()` / `SetPrototypeOf(p)` | returns bool |
| [[IsExtensible]] / [[PreventExtensions]] | `IsExtensibleOp()` / `PreventExtensions()` | |
| [[GetOwnProperty]] | `GetOwnProperty(key, out desc)` | returns whether it exists |
| [[DefineOwnProperty]] | `DefineOwnProperty(key, in desc)` | returns bool; `ValidateAndApply` is ValidateAndApplyPropertyDescriptor |
| [[HasProperty]] | `HasProperty(key)` | |
| [[Get]] / [[Set]] | `Get(key, receiver)`, `Get(key)`; `Set(key, value, receiver)` | |
| [[Delete]] | `Delete(key)` | |
| [[OwnPropertyKeys]] | `OwnKeys(List<PropertyKey>)` | appends in spec order (indices ascending, strings in creation order, symbols) |
| [[Call]] / [[Construct]] | `Call(this, args)`, `Construct(args, newTarget)` | overridden by function objects |

Helpers on `JsObject` that are the spec's abstract operations: `CreateDataProperty`, `CreateDataPropertyOrThrow`, `DefinePropertyOrThrow`, `HasOwnProperty`, `SetOrThrow(key, v)`. For building a built-in's own properties use the *direct* definers, which skip the checks because the object is fresh: `DefineDirect(key, value, flags)` and `DefineAccessorDirect(key, getter, setter, flags)`.

To make an exotic object, subclass `JsObject` (or `JsArray` for array-likes that store elements densely), pass the prototype to the base constructor, override the internal methods your spec section lists, and set `ClassName`. Internal slots are plain C# fields on your subclass: an `IsMyThing(this)` check is `thisValue.Ref is MyThing`. Do not use shape slots for internal state.

Large objects are cheap to build one property at a time: a `Shape` indexes its keys only after it has been looked up several times, so a built-in prototype with dozens of `DefineDirect` calls does not index every intermediate shape. Code that holds a `Frame` or an `Env` past the call that created it must mark it (an `Env` with `Env.MarkCaptured`; a `Frame` must not be held once its call has completed), because finished frames and uncaptured environments are reused; see `executor.md`.

Arrow functions of one code start with one shared array for their `length` and `name` values. A path that writes an existing slot of an object in place (redefinition, deletion, reuse of a deleted slot) copies a shared array first (`JsObject.OwnSlots`). Assignments to writable properties need not, because neither shared property is writable until it has been redefined.

### Deferred own properties

An ordinary function's own `prototype` object (ECMA-262 10.2.5 MakeConstructor) is created the first time anything can observe it, because most closures never use it. `ScriptFunction` created with `lazyPrototype: true` has the shape from `Realm.FunctionShape(proto, 3)`: `length`, `name`, then `prototype` flagged as an accessor with an empty slot, and `JsObject.Lazy` is set. The flag marks the slot as not a data property, so no cached or direct slot read ever uses it. The function overrides `GetOwnProperty` and `TryGetOwn` (for the key `prototype`) and `DefineOwnProperty`, `Delete`, `OwnKeys`, `SetPrototypeOf` and `PreventExtensions` (always) to call `Realize()`, which creates the object, switches to the ordinary shape (`FunctionShape(proto, 1)`) and clears `Lazy`. The non-virtual storage primitives on `JsObject` (`AddProperty`, `ReplaceProperty`, `DefineDirect`, `DefineAccessorDirect`, `RemoveSlot`) realize first, so a property added to a function still comes after `prototype`. A new virtual that exposes or changes an object's own keys must do the same if it can be reached on a `Lazy` object; code that only reads `length` and `name` through the shape needs nothing.

`Shape.DigitKeys` counts the keys that start with a decimal digit (kept in step by `Add` and `Remove`, also in dictionary mode). `ArrayAlgo.ChainIndexFree` uses it, so `push` and similar fast paths decide in constant time per prototype whether an index key could be intercepted.

### Property reads that reach a prototype

A named property site (`PropCache`) remembers three kinds of hit: an own data slot, a data slot on the receiver's direct prototype (the interpreter reads it inline), and a `ChainHit` for everything else that is found on a prototype: a hit several prototypes away, an accessor on any prototype (the getter is called with the original receiver), or a hit on a prototype in dictionary mode. A `ChainHit` records the receiver's shape, each prototype between the receiver and the holder with the shape it had, and the holder's slot. It is valid while the receiver has that shape and every recorded prototype still has its shape and `Shape.Version`. Walks, and the hits for a site's earlier receiver shapes, name shapes by `Shape.Id` and hold no object: the walk follows the receiver's own prototype chain. Keeping the objects would keep the prototypes of receivers the program has dropped, and everything their methods close over. Only the newest hit of a site holds its shape and holder. This is sufficient because an ordinary shape includes its prototype and is replaced whenever a key is added, removed or reconfigured, and `Version` counts the same changes (add, remove, `SetFlags`, `Compact`, `WithProto`) for a dictionary-mode shape, which is mutated in place. `AddDeferred` does not count: a deferred key already exists for a lookup that asked for it, and a miss on a pending shape resolves the key before the walk moves on. The slot is read again on every hit, so a new value or getter is seen without invalidation. The fill walk refuses (and the read takes the ordinary path) when an object on the way overrides `[[Get]]` (Proxy, typed arrays, namespaces), is exotic in its own keys, or still has deferred own properties, when the receiver is in dictionary mode, when the name is an integer index or when the accessor is the legacy `caller` of a function. An accessor the receiver has itself is remembered too when the receiver is a host object, also when it is reached through a WindowProxy (`window.document`): the hit names the receiver's shape and slot, and the getter is read from the receiver each time. What a Window has itself is read through its proxy under the Window's shape, with the one level of nesting the proxy's `[[Get]]` counts. An object with named properties is asked for the name first, as Web IDL has it; only a name it does not have is looked for on the interface prototypes, through the interface's member cache. A site gives up after 16 walks, so a polymorphic or missing-property site does not pay for repeated fills. `PrototypeChainCacheTests` covers each invalidation (set, delete, `setPrototypeOf` at every level, data to accessor and back, shadowing, Proxy, dictionary-mode and lazily built-in prototypes).

## The realm model: built-ins created on demand

A new realm is four objects: the realm, `Object.prototype`, `Function.prototype` and the global object. Everything else (every constructor, prototype and namespace, the Intl objects included) is created the first time a script, or the engine on its behalf, reaches it. An engine that only computes with numbers and strings never creates one, which is what makes engine creation cost a few hundred nanoseconds and under 2 KB.

The built-ins are split into **areas** (`Area` in `Runtime/RealmAreas.cs`): Object, Function, Errors, Symbol, Iterators, Array, String, Boolean, Number (with the global `parseInt`, `parseFloat`, `isNaN` and `isFinite`), Uri (`decodeURI`, `encodeURIComponent`, `escape` and the others), BigInt, Promise, Generators, Globals (`eval`), MathJson, Collections, Weak, Reflect, Date, Proxy, BinaryData, RegExp, Intl, Host and Basics (`globalThis`, `undefined`, `NaN`, `Infinity`). `Builtins.FillArea` runs one area's setup code, in the same order the whole realm was once built in (the enum is that order, so the global object lists Boolean, Number, the URI functions and BigInt where the single Number area used to put them). Creating an area is the engine's own work: it is not charged to fuel or the allocation limit, and it runs with the realm's own agent current whoever asked.

An area is created by whichever of these reaches it first:

- **A global name.** The global object starts with an empty dictionary shape carrying a `PendingContents` hook. A lookup that misses calls the hook, which creates the area that defines the name (`AreaTables.GlobalArea`) and looks again. A user `var Array` therefore finds the built-in first, as before; `delete` and redefinition act on the real property.
- **An object that starts empty.** `Object.prototype` and `Function.prototype` are created with an empty pending shape (`ShellContents`). Their first property lookup, from any code that goes through `Shape.Lookup`, creates their area. Listing keys, adding a property and the other storage primitives complete them first (`JsObject.Lazy`, `Shape.Pending`).
- **A realm field.** `Realm.ArrayPrototype`, `StringPrototype`, `PromisePrototype`, `ErrorPrototypes`, `RegExpData` and the other named intrinsics are properties that create their area when read before it exists. Creating any object with such a prototype reads the property, so an object never exists without its prototype's methods.
- **A named intrinsic.** `Realm.Intrinsics["%Map.prototype%"]` and `TryGetValue` create the area `AreaTables.IntrinsicArea` names.

What stays exactly as it was, and is checked by `RealmAreaTests`: the key order of every object (a dump of everything reachable from the global object is equal to the one of a realm built all at once, whatever order the areas were created in), attributes, function `name` and `length`, identity of every function, `Object.getOwnPropertyNames(globalThis)` (built-in names in their original order, then the script's, a built-in that was deleted and defined again after them), proxies over the global object, `delete` and redefinition of built-ins, separate realms, and the record log (replay creates the same areas in the same order, because the script touches the same things).

**Methods are made when they are found.** Inside an area, `r.Method(target, name, length, fn)` does not create the function object. While an area is being built it records the key on the target (a dictionary shape with a `MethodTable` hook): the slot holds the code and the length, the entry is flagged deferred. The first `Shape.Lookup` that finds the key creates the `NativeFunction` in that slot, so every reader that goes through `Lookup` sees a complete property, in the key order and with the attributes the area defined. The rules:

- Code that needs the function object itself (to store it, alias it, give it properties) calls `r.MethodNow(...)`, which has the old behaviour and returns the function. So does a step that replaces a method the owner area already defined (`MethodNow` overwrites in place; `Method` must only add a key the object does not have yet). `RealmAreaTests` lists the keys of every reachable object and fails on a repeat.
- A step that replaces a method the owner area defined and only changes its code (ECMA-402's `toLocaleString` and `localeCompare`) calls `r.MethodReplacing(...)`, which swaps the deferred code in place and creates no function object.
- An object almost no script reads (`Array.prototype[@@unscopables]`, `%IteratorHelperPrototype%`, `%WrapForValidIteratorPrototype%`) is made with `DeferredContents.Create`: it starts with an empty pending shape and its properties are defined when something first looks at it, outside any area (so it takes no shared-layout number).
- The name of a deferred method is its key (`[Symbol.x]` for a symbol); a method with another name uses `MethodNow`.
- When the area is done the object is sealed: `JsObject.Lazy` is set, and anything that lists or changes its own properties (`OwnKeys`, `AddProperty`, `DefineDirect`, `RemoveSlot`...) first creates every outstanding function and goes back to an ordinary shape (`Realize`). An object that lookups found 64 times is finished the same way, because property sites cache only ordinary shapes and a hot `Math.floor` or `arr.push` must not stay on the dictionary path.
- Until its key index exists a dictionary shape scans its entries (at most 8 lookups, and always while its area is still adding), so building an object does not build a hash table.
- `Object.prototype` and `Function.prototype` answer a name their areas never define (`toJSON`, `then`, a data key) without building the area (`ShellContents.Defines`; a test compares the lists with what the areas create).

**Host-defined globals (`ScriptEngineOptions.CreateGlobal`, `ScriptEngine.CreateRealm(JsGlobalFactory)`).** The realm creates `Object.prototype`, `Function.prototype` and `Array.prototype` (a pending shell of the Array area: `Realm.ArrayPrototype` is readable inside the factory and `[].map` works as soon as a lookup reaches it), calls the factory, and makes the object it returns the global object. The built-ins are not installed on it: `GlobalContents.Attach` puts the same hook the default global has on its shape (dictionary mode, `Pending`), so a lookup of a built-in name the host object lacks creates that area. The host's own properties win because they exist before the hook is asked. While the factory runs `Realm.Global` is not set and an area must not be created (a factory may use the three prototypes and plain objects; `JsRealm.WhenReady` actions run after the realm is complete). The names are the ones in `AreaTables.Data.cs`: a new global built-in needs its entry there, nothing else, for default and host-defined globals alike. `Object.getOwnPropertyNames` on a host global lists every built-in after the host's own properties.

**Shared layouts.** The areas build the same objects with the same keys in every engine, so the key list of a built-in object is kept once per process (`SharedLayout`, immutable, published with a compare-exchange). The first engine to finish an object while an area is being built records its keys and attributes; every later engine's object starts as a dictionary shape that *follows* the layout: adding a key only checks that it is the next key the layout has, and the shape holds a count instead of an entry list and key index. Objects are matched by their creation order inside the area (`Realm.NextTableId`: area number, then ordinal among the objects that got a table), so an area must create its objects in a fixed order independent of options (a conditional object goes after the unconditional ones). A shape stops following the moment anything else happens to it (a different key, a changed attribute, a delete): it copies the keys it has into private storage and carries on as an ordinary dictionary, so a layout can never make an object wrong, only less cheap. Objects that follow a layout stay dictionaries (sealed, `Lazy`) until `Realize` or 64 lookups. A small dictionary (48 keys or fewer) is scanned for its first 64 lookups before it builds a hash index, and not at all while its area is still adding to it. Use `DefineDirect` (not `CreateDataProperty`) for keys of an area's own objects: it takes the layout path.

Rules for a new or changed built-in area:

1. An area creates every property of the global names and intrinsics it owns, and writes into no object another area owns. A step that must extend an object of another area (the RegExp-based `String.prototype` methods, `Error.isError`, `Promise.try`, `Object.hasOwn`, the ECMA-402 locale methods that replace `toLocaleString` and friends) is called from `FillArea` right after the owner's setup, in the order it used to run.
2. A new global name or named intrinsic goes into `Runtime/AreaTables.Data.cs`. `RealmAreaTests.AreaTablesMatchWhatEachAreaCreates` creates the areas one by one in the original order and fails when the file disagrees; setting `ONEECMA_WRITE_AREA_TABLES` to a path makes it write the new file.
3. Read another area's objects through the realm fields, `Intrinsics` or the global object, never from a captured local of another setup, so the other area is created when you need it. Setup code that needs an object of its own area before it has set the field must create it first.
4. Per-process state that setup uses must be immutable (`AreaTables` builds its dictionaries once and only reads them); anything mutable belongs to the realm. Engines run on separate threads.
5. Code that lists or counts an object's own properties without `OwnKeys` (diagnostics, previews) uses `JsObject.OwnPropertyCount`, which completes a pending object first.

Small things that keep an engine cheap to create: collections that most engines never use (the inbox queue, the symbol registry, the weak-reference tracker, host-task tables, the random generator of the default host, the compiler's constant and name indexes, the parser's error bookkeeping) are made on first use.

### Strings built by concatenation

`a + b` of two strings whose joined length is 24 or more makes a `Rope` node and charges 48 bytes. The characters are charged when the rope is first observed (`AsString`, `Rope.Flatten`), which copies once from the end of the result, following the left spine without a stack and keeping a small stack only for right children that are themselves ropes; flattening never recurses on the host stack. A flattened node keeps its string and drops its children. `length` on a string primitive and a `String.prototype` method lookup (`GetStringProp` in the VM) do not flatten. A value that a host function receives is always a flat `string`. While a limit report is being described, memory charges are recorded but do not raise a second limit (describing a frame previews its string locals, which flattens ropes).

## Native functions

```csharp
internal delegate JsValue NativeFn(JsValue thisValue, ReadOnlySpan<JsValue> args, JsObject? newTarget);
```

`newTarget` is null for a call and the constructor for `new`/`Reflect.construct`. A function that is not a constructor ignores it. Arguments beyond `args.Length` are undefined: always read with `Ops.Arg(args, i)`. Do not keep `args` beyond the call (it is a span over the VM stack).

`Realm` registers things. Inside `Builtins.SetupXxx(Realm r)`:

```csharp
JsObject proto = new JsObject(r.ObjectPrototype);              // the prototype object
NativeFunction ctor = r.Ctor("Thing", 1, (t, a, nt) => {       // defines global Thing, %Thing%, .prototype, .constructor
    if (nt is null) throw Errors.Type("Constructor Thing requires 'new'");
    JsObject o = Ops.OrdinaryCreateFromConstructor(nt, static x => x.ObjectPrototype); // honours newTarget.prototype
    return JsValue.FromObject(o);
}, proto);
r.Method(proto, "size", 0, (t, a, nt) => ...);                 // writable, configurable, non-enumerable; name and length set
r.Method(proto, WellKnown.Iterator, "[Symbol.iterator]", 0, fn);
r.Getter(proto, "size", "size", (t, a, nt) => ...);            // accessor, name "get size"
Realm.Value(ctor, "MAX", JsValue.FromNumber(7), PropFlags.None);
r.Intrinsics["%ThingPrototype%"] = proto;                      // for other areas and for realm-aware lookup
```

`r.Fn(name, length, fn)` makes an anonymous-parent function value without defining it anywhere. Register the area by adding a `SetupThing(r)` call to `Builtins.Setup` (order matters only when your area needs another's prototype: call yours after it). Use `r.Intrinsics` for anything another area or the VM must find by name. Add a named field on `Realm` only when the VM needs it on a hot path.

`Agent.Current` is the running engine on this thread; `Ops.CurrentRealm` is its current realm (the realm of the running native function). Built-ins that run when the realm differs from the creating realm (cross-realm `newTarget`) use `Ops.GetPrototypeFromConstructor`, which does the spec's GetFunctionRealm fallback.

## Throwing

Throw `Errors.Type(message)`, `Errors.Range`, `Errors.Reference`, `Errors.Syntax`, or `Errors.Make("URIError", message)`. They return a `JsException` to `throw`. They create the Error object in the current realm and capture the stack. The `message` is the headline text exactly as Node prints it in `err.message`: take it from running Node on the failing call, never invent it. Use `Ops.DisplayValue(v)` where V8 interpolates a value (`Object prototype may only be an Object or null: undefined`) and `Ops.ObjectLabel(o)` for `#<Object>`.

```csharp
if (thisValue.Ref is not JsThing self)
    throw Errors.Type("Method Thing.prototype.size called on incompatible receiver " + Ops.DisplayValue(thisValue));
```

Never throw another .NET exception type on purpose; an unexpected one becomes an internal-error report. Limits are thrown by the agent (below), not by you.

## Fuel, memory and time

`Agent.Current.Tick()` spends one unit of fuel; `Charge(n)` spends n. At the end of each 4096-unit chunk the agent polls the cancellation token and the wall clock, and stops the run when one says stop: fuel or time throws `JsLimitException`, and cancellation throws `OperationCanceledException` (no report). Script cannot catch either.

Fuel does not measure every built-in: many cost a step or so however long their input is, and an allocation poll (once per MiB charged) does not cover those that allocate nothing. So every call of a built-in, a direct `eval` included, also looks at one flag before it does anything. `Interrupt`, `Terminate`, a cancelled token and a timer set for the wall-clock deadline raise it; only then are the stop request, the token and the host's monotonic clock read. The timer says when to look and the host clock decides. A loop of slow built-in calls therefore ends at the first call after the reason arose, so a run overshoots by at most about the one call that was running (on a busy thread pool the timer can come late, and the other polls still apply). One call on a very large input (tens of millions of characters or elements) can take seconds and is not interrupted. A loop made of operators alone has no built-in call. The operators that read a long string cost fuel by its length instead (from 4,096 characters): converting it to a number (`+s`, `s * 1`, `s < 5`, `s == 5`, `s++`) using it as a property key (`o[s]`, `s in o`, `delete o[s]`) and copying a property with such a key by spread or rest cost `length / 16`, so such a loop reaches the polls too. A `for-in` over 4,096 keys or more costs `keys / 16` when it lists them, and the keys of a string or typed array of 1,048,576 elements or more (40 bytes each) count against the allocation budget before they are listed. Looking spends no fuel. A replay has no timer: it stops at the call the log names.

A walk up a prototype chain can only go round for ever through a proxy or a window proxy, so their [[GetPrototypeOf]] spends a unit. Building a report spends nothing and raises no limit of its own.

Rule: **every native loop whose trip count depends on script data calls `Tick()` once per iteration** (or `Charge(n)` with n the unit count for a bulk operation), including loops that only call into non-charging code. That covers `sort`, `join`, `repeat`, `padStart`, `flat`, `fill`, `indexOf`, `copyWithin`, `splice`, string building, iteration helpers, and RegExp backtracking. Calls into script (`Ops.Call`) are charged by the VM already. A loop of a few constant iterations needs nothing.

Before allocating something sized by script data (a string result, an array of length n, a buffer), call `Agent.Current.Alloc(bytes)` first. It counts bytes *requested* cumulatively (not live bytes) against `EngineLimits.MaxAllocatedBytes`. Strings longer than `EngineLimits.MaxStringLength` must throw `Errors.Range("Invalid string length")`. Arrays of length over 2^32-1 throw `RangeError: Invalid array length`.

**What is charged** (all before the allocation, in the same order in a recorded run and in its traced replay; nothing is charged while a report is being built):

| Growth | Charge |
|---|---|
| Dense array storage: `JsArray.GrowDense`, the `JsArray(proto, capacity)` constructor, and the in-place growth in `push`, `unshift`, `splice`, literals, spread and rest | 16 bytes × the new capacity, each time the store is reallocated (doubling, so a loop of `n` pushes is charged about `2n × 16`). Holes that allocate nothing (`new Array(1e9)`, `length = 4e9`) are free until written. |
| Lists built by built-ins (`Array.from`/spread/`new Set(iterable)` through `IterableToList`, sort and copy lists, `CreateListFromArrayLike`, typed-array `filter`) | 16 bytes per element |
| Typed arrays, `ArrayBuffer`, resize, `transfer`, `set` through a snapshot, base64 and hex decoding | the byte count (`CreateBlock`); typed-array sort 32 bytes per element |
| Map, Set, `WeakMap` and `WeakSet` entries, `FinalizationRegistry.register` | 80 bytes per new entry; 96 per registration |
| Disposable stacks | 80 bytes per resource `use`, `adopt` or `defer` adds; 128 per stack, the one `move` makes included. The resources of a `using` declaration are not charged one by one: the source bounds them |
| Strings | 2 bytes per code unit when a rope is flattened or a string is built (`repeat`, `pad*`, `replace*`, `JSON.stringify` and `join` as the builder grows, then the final string); a rope node costs 48 |
| Object property storage | 96 bytes for each property added beyond the 32nd on one object |
| Objects, arrays, closures, promise combinators | small constants (48-400) |
| Symbol registry | `Symbol.for` of a new key: 2 bytes per key character + 160 |
| Job queue | 128 bytes per queued job, returned when the job runs; a promise reaction 96, plus 448 when it has a result capability (record and two resolving functions), returned when it fires; a promise object 112 |
| Functions | a script function (closure, method, class constructor, generator, async) 224; the `prototype` object when first needed 160; a bound function 192 + 16 per bound argument; a built-in function made at run time (`Fn`) 192 |
| Environments and frames | an environment record 80 + 16 per slot, billed when it is first held by something that outlives the call (a closure, a generator, an arguments object) or, in async, generator and module code, when it is created; a call frame 240 + 16 per stack slot for the slots that are not frame-resident bindings. Frames and environments taken from a free list are not new memory. The rule is the same in both execution modes, so the same script reaches the same limit at the same step in each; a generator object 128 (async generator 256); an arguments object 200 + 72 per argument (+4 when mapped) |
| Other objects | an error 256 + 96 per captured frame + 4 per character of the stack text; `WeakRef`, `FinalizationRegistry` and `Proxy` 160; a RegExp compilation 512 + 48 per pattern character (and one step per 8 characters); an Intl object 1024 |
| BigInt | the result of every operation on numbers over 64 words (4 bytes each): `a + b`, `a * b` (both sizes added), quotient and remainder, shifts, `**`, `asIntN`/`asUintN`, conversion to digits |
| Collation | while a long compare (two strings of 2,048 characters or more together) runs, 96 bytes per character of both, returned when it ends; so one compare cannot hold more than the limit |
| Values from the host | a value a host function returns, a settled host task or promise delivers, or a replay reads back from the log: 4 bytes per string character + 32 (the engine's copy and the log's), BigInt 8 bytes per word + 32, 16 per array element, 96 + 2 per key character per object property, 64 for anything that is not data. Walked to the same nodes the log codec does (at most 20,000), so a replay charges what the recorded run did |

**BigInt cost model.** Fuel is charged before the kernel runs, from the operand sizes in 32-bit words (`w`): add, subtract, bitwise, shift, negate and the Number conversion `w / 8` once past 64 words; multiplication of `m` by `M` words `m*M/400 + M/8 + 16`; `**` about four thirds of the multiplication of its last squaring; division and remainder `q*d/300 + w` for `q` quotient and `d` divisor words; `toString` in a radix that is not a power of two, and in radix 10 past 2,048 words, `w*w/16`; digit parsing (`BigInt(string)`, a comparison of a string with a BigInt, `parseInt`, `Intl` hex, octal and binary strings) past 64 digits `n*n/2048 + n/8` for `n` digits, and past 10,000 digits `n/8` in a radix that is a power of two and `n + 2*(h*h/400 + h/8 + 16)` in any other, where `h` is half the result in words. `parseInt` in a radix other than 10 returns Infinity without building a number once the digits pass 2^1024. BigInt literals are not charged (no source text is), but one past 10,000 digits polls cancellation, the clock and stop requests, also inside `eval`; these polls are not numbered in the record log, so a run they end is not replayable. `Intl` number formatting of more than 10,000 integer digits charges 4 steps and 32 bytes a digit before it rounds and groups them, a numeric string of more than 10,000 characters one step a character before it is read, and a BigInt past 4,096 words is turned into decimal digits in polled pieces. 10,000 digits is the one threshold: up to it the older, slower work takes at most some tens of milliseconds, and charges and polls are exactly those of 1.6.0, so its recordings replay. Above it they differ; the record log marks each such conversion (tag 46), and a replay of a recording without the mark reports a divergence. An operation larger than the remaining fuel throws the fuel limit before it starts. Multiplication, `**`, parsing and digit conversion run in pieces (Karatsuba down to 128 KiB operands, each multiplied in one BCL call of a few tens of milliseconds, for multiplication; 9 or so digits per division for conversion, 64 chunks for parsing) and call `Agent.CheckInterrupts` between them, which polls cancellation and the wall clock, so the latest they notice is a few tens of milliseconds after it. Division, remainder and the BCL's decimal conversion of up to 2,048 words cannot be interrupted: one of them is refused (`LimitKind.Fuel`) when its estimate exceeds `Agent.MaxUninterruptibleWork` (100 million steps, about 1.5 s), and refused (`LimitKind.WallClock`) when it could not end before the deadline. The existing cap on the exponent of `**` (10,000,000) and on shifts (10^9 bits) stands.

**Chains.** A script chooses how long a prototype chain, a chain of bound functions or proxies, or a chain of scopes (each direct `eval` can add one) is. A walk along one costs a step for every link after the first 64, so that it reaches the clock and cancellation poll while it runs: property reads and stores, `in`, `for-in`, `instanceof`, `isPrototypeOf`, `setPrototypeOf`'s cycle check, the lookups made to name a value in an error, looking through proxies and bound functions, and resolving a name through scopes. Shorter chains are free. The property caches remember only walks of a few links, so the bill does not depend on whether a cache answered, and it is the same in both modes, in compiled code and in a replay. Calling or constructing a chain of bound functions costs a step per link from the first. `JsRealm.TryGetData` is not billed and answers only within 1,000 prototypes. Apart from fuel, the clock, cancellation and interrupts are also polled for each mebibyte charged to the allocation limit, so that a loop of large copies notices them.

**Long strings.** Comparing, hashing and collating strings costs fuel in proportion to their length, so a loop over long strings reaches the clock poll like any other loop. Strings under 4,096 characters, and comparisons of strings of different lengths, are free. From 4,096 characters: `===`, `==`, `Object.is`, `Map`/`Set` key equality and `switch` cost `length / 64` steps when the lengths are equal; ordering (`<`, `>`, `<=`, `>=`, the default `sort`) costs `common prefix / 64`; hashing a `Map` or `Set` key costs `length / 16`. Collation (`localeCompare`, `Intl.Collator.prototype.compare`, and so sorts that use them) costs `length / 64` for the check of equal strings and then, for a pair of 2,048 characters or more together, `12` steps per character of both strings before the keys are built; like division, a compare is refused up front (`LimitKind.Fuel` above 100 million steps, about 8 million characters together; `LimitKind.WallClock` when it could not end before the deadline), because it cannot be interrupted midway. The sort keys count against the allocation budget while they exist (96 bytes per character), so a compare larger than what is left of `MaxAllocatedBytes` ends in a memory report before it allocates.

**Values from the host.** What a host function returns, a host task delivers or the log replays is charged to the allocation budget as it enters the engine (see the table). A host function returning large strings in a loop therefore ends in a memory report. For a recorded run the charge follows the log entry, so a replay, which reads the entry and then charges, stops at the same call.

**Out of memory.** A .NET `OutOfMemoryException` that reaches the engine boundary (a host function or constructor, a host task, a job, a built-in) is not a script error: the run ends with `LimitKind.Memory` and a report whose headline is "Execution ran out of memory: the process could not allocate more" (it names no limit, since `MaxAllocatedBytes` did not trip; the budget's own message, "Execution exceeded the allocation limit of N bytes", appears only when it does), script `try`/`catch` and `finally` blocks do not see it, and the record log is marked not replayable (the replay would not meet the failure).

A request that is over the limit throws `JsLimitException` (`LimitKind.Memory`) before anything is allocated. A request .NET cannot satisfy (more than 2^31-57 array slots, a block over the maximum) is a `RangeError`; an allocator failure while growing an array is a memory-limit report. The limit is a cumulative total of bytes requested, not live bytes: it bounds what the script asked for. The charges are fixed estimates of the .NET footprint of each structure, so live memory stays in proportion to the limit but can exceed it by a small factor that depends on the platform (measured at about 1.1× on x64 and under 2× on arm64 for closure, symbol and promise loops), plus the old and new arrays of one reallocation. Hosts that need a hard ceiling on process memory should set the limit below it accordingly. A live-bytes limit would need deterministic release accounting and is not provided.

**Explanation budget.** A traced replay (the one that explains an uncaught error) spends from its own counters, not from the script's: work units and retained entries, both plain counts (500,000,000 and 1,000,000), so the same run always spends the same. Code that does work only for diagnostics (previewing locals, listing keys, recording origins) calls `Agent.Current.Trace?.Spend(n)` with the number of items it looks at, or registers what it keeps alive; spending past the budget throws a `JsLimitException` the explainer turns into the note `explanation unavailable: the explanation exceeded its work budget`. Diagnostics code must never walk a whole object: preview more than 200 properties by count. Details: `docs/record-log.md`.

## Budgets per host entry

`EngineLimits.Fuel` and `WallClockMs` cover the engine's whole life, and so does the allocation count. A long-lived engine (a REPL, a page, a server-side realm) runs each event, request or command under a budget of its own:

```csharp
engine.RunWithBudget(() => engine.Call(handler, default, [request]));
engine.RunWithBudget(() => engine.Evaluate(cell), freshAllocation: true);
await engine.RunWithBudgetAsync(() => engine.EvaluateAsync(source));
```

| Rule | Behaviour |
|---|---|
| What opens one | Only host code, by calling `RunWithBudget` or `RunWithBudgetAsync`. Script cannot. |
| Fuel and wall clock | The full `Fuel` and `WallClockMs`, read when the budget opens; the clock starts then. |
| Allocation | Unchanged unless `freshAllocation` is set: then the count starts at zero against `MaxAllocatedBytes`. |
| What it covers | All script the body runs, including every job a drain runs. |
| End | The budget that applied before is restored exactly (remaining fuel, deadline, allocation count), also when the body throws. |
| Nested entry (script, host, script) | Spends the budget around it. A host function that calls `RunWithBudget` gets a separate one; its steps do not count against the outer budget, but it cannot run past the outer wall-clock deadline. |
| Async | One async budget at a time, opened while no script is running. It stays open while the host waits, and whatever else runs on the engine meanwhile is charged to it. |

**With `freshAllocation`, the limit bounds what one budget requests, not what the engine holds.** A script that keeps data across budgets can grow past `MaxAllocatedBytes` without reaching it. A host running untrusted script this way should watch process memory and discard the engine when it grows too large.

**Nested budgets multiply.** A script that can make a budget-opening host function run in a loop gets that budget once per call, limited by the outer step budget only in the number of calls. Open inner budgets only where that is intended, and set a wall clock on the outer one.

**Charges given back.** A queued job and a promise reaction return their charge when they run, to the count that paid it. If that budget has closed, nothing is returned, so no budget gains room it did not pay for.

**Fuel invariants** (for code that runs script): `Agent.Fuel` is a `long` decremented in place, with `Refill` when it goes below zero; a budget changes only when host code enters script, so code that keeps fuel in a local writes it back before a call out and reads it again after; refill points depend on the work alone, so a replay stops at the same instruction.

## The .NET garbage collector

Script objects are ordinary .NET objects. A program that builds and drops trees of small objects (a UI library rendering) has some of them in use whenever a collection comes, scattered among dead ones, and the runtime's compacting collector pays for each survivor. The pause follows what is in use, not what was allocated, and on a loaded machine it can be several times longer than on an idle one. The host chooses the collector; these settings are the host process's, not the engine's:

- **Server collector** (`<ServerGarbageCollector>true</ServerGarbageCollector>` or `DOTNET_gcServer=1`) marks and moves on several threads. In our render workloads it cut pause time to between a fifth and two thirds, for some extra memory. Leave the heap count to the runtime.
- **A large young generation** (`DOTNET_GCgen0size=0x10000000`, 256 MB) means fewer collections, so fewer survivors are copied: less than half the pause time, for about 200 MB more peak memory.
- **A small young generation hurts.** At 16 MB (`0x1000000`) pause time went up to three times, because every collection pays again for what is in use. The same holds for any setting that makes the young generation smaller.
- **Concurrent collection off** (`DOTNET_gcConcurrent=0`) gave fewer collections and shorter total pauses in some runs, with about twice the peak memory.

Measure with the host's own pages: the effect of each differs between programs.

## Engines on several threads

A host runs one engine per agent on its own thread, all in parallel, so nothing under `src/` may keep mutable state that two engines can reach. The audit (every `static` member of the engine) found three kinds, and a new static has to be one of them:

1. **Immutable data built once**: the Unicode and CLDR tables, the case and identifier tables, the keyword table, `RangeSet.Empty`, the well-known symbols (shared by identity, never registered or mutated), `PropertyKeyComparer`. Lazy ones are published under a lock or with `Lazy<T>` (`CldrData`, `TimeZoneData`, `TimeZoneNames`, `Aliases`, `KeywordAliases`, `RegExpUnicode`), and the objects they publish are not modified after construction.
2. **Thread-local**: the current agent, the array-join cycle guard, the marshalling depth and the root collator are `[ThreadStatic]`.
3. **Per engine, reached through the agent or the realm**: the null-prototype shape root, the symbol registry, the job queue, the wait state of Atomics, the Intl service caches (`ConditionalWeakTable` keyed by realm), the RegExp pattern cache, the token cache (keyed by source text).

Two statics are test knobs and not engine state: `BigMath.BlockBytes` (read-only for engines) and the never-assigned `RegExpHook.Factory`. `SourceText` computes its line table on first use; two threads can both compute it and store equal arrays, which is harmless. A stress test (`ThreadingTests`) runs many engines on many threads doing Intl, RegExp, collections, BigInt, Date, classes and promises and compares every result with the serial run; the test262 runner also runs every test on its own engine in parallel.

An engine is not bound to a thread. `ScriptEngine._ownerThread` is the managed thread inside the engine now, or 0 while idle: the outermost entry call claims it with one compare-exchange and clears it on exit, so an idle engine can be entered from any thread (a caller resumed on another pool thread after an `await` needs nothing special), and a second thread entering while the first is inside is refused with `InvalidOperationException`. The agent and the thread-static guards are installed on entry and removed on exit, so nothing outlives a call on the thread that made it. `Terminate` and `Interrupt` take no claim.

The things that cross engines are exactly: `SerializedValue` bytes, `SharedBlock` (a shared buffer's bytes, length and wait lists, all under one monitor), and what a host puts in `HostObjectState`. A new feature that lets a value or object reach another engine must go through one of these.

## No host recursion that follows script depth

The VM runs JS-to-JS calls on an explicit frame stack, so JS recursion does not consume the .NET stack. Native code that calls back into script (`Ops.Call`, `Construct`, a getter reached by `Get`, a Proxy trap) does consume it. Each such re-entry asks whether the thread has stack left (`Agent.HasStack`), and when it has not, script gets `RangeError: Maximum call stack size exceeded`, which it can catch, as at `MaxCallDepth`. So recursion through built-ins goes as deep as the thread allows: about 170 levels of `map` or 50 of a host function on a 1 MB thread, about 5,800 and 1,700 on 16 MB (measured on Linux x64). The compiled tier and the interpreter use different amounts of stack a level, so that depth differs between them, and close to a fuel or allocation limit one of them can reach the limit where the other ends in the RangeError. A host that wants a count of its own sets `EngineLimits.MaxNativeDepth` (default: none); past it the run ends with a limit script cannot catch, like the other limits. So:

- Calling script from a native is fine; the count is automatic.
- A run-time structure is as long as the script, its module graph or the host made it. Native code that walks one is a loop wherever it can be: module export resolution, exported names, evaluation and async settlement, bound functions of bound functions, the queue of an async generator, prototype chains, including those through typed arrays, errors and platform objects, and `instanceof` through bound functions.
- What has to recurse counts each level with `Agent.Descend()` / `Ascend()`, one count for all of it, with `Ascend` in a `finally`. The bound is `Agent.MaxNesting`, 600 levels, past which the script gets `RangeError: Maximum call stack size exceeded`. A level is one built-in called by native code (a callback that is itself a built-in or bound function, an accessor, `toString`, a trap, the `next` of the iterator under a helper) or one internal method of a proxy. Built-ins called by script are not counted. Walks with a bound of their own (structured clone, JSON Schema validation, marshalling, `join`) keep it.
- The bound is chosen to fit a thread with 1.5 MB of stack. Each level also asks the runtime whether the stack has room, so on a smaller thread the same RangeError comes earlier: at 1 MB a few shapes (chains of iterator helpers, for example) stop between 400 and 600 levels, and at 256 KB most stop below 200. Where the stack decides, the point depends on the host's thread and on how the runtime compiled the code, so the record log notes it (`StackOut` in [record-log.md](record-log.md)) and a replay stops at the same level.
- A platform object that asks its prototypes about a name (the named-property visibility check, a legacy object's [[Set]]) and a WindowProxy count a level too. `String()` of a thrown value and an error's `stack` header read `stack` from an error that is another's `name` or `message`; past the bound such an error is written `[object Error]`.
- A regular expression pattern nests at most 200 deep, and its parser and compiler also ask for stack at each level. A pattern compiled with too little stack left, by script, by the parser checking a literal or by the host (`RegExpValidator`, `RegExpProgram.Compile`), is compiled again on a large stack.
- The host's .NET code, however script reaches it, starts with `EngineLimits.HostStackReserve` free ("Stack for host functions" in `host-api.md` has what that is on each thread size). Nothing checks this where the host is called; it is kept where script recursion takes host stack: compiled calls, calls from native code back into script, `Descend` and the structured clone walks. Each asks that the reserve is still free below its own stack address (`Agent.HostStack.cs`). A thread records the lowest address proven usable and proves further down, by allocating, only when a check needs it. A recursion that has no room ends in the RangeError above, noted in the record log; a compiled call that has none continues in the interpreter, which nothing can observe. A new recursion that script can lengthen must ask the same way.
- What a report does must not throw its way into another report: while frame locals are listed, a module namespace export that is not initialized yet is left out.
- An exception must not be caught and thrown again on a path that nests: `catch { ...; throw; }` keeps the whole dispatch below it on the stack, some kilobytes a level. Note the exception in a filter and act in `finally` (`Unwind`).
- Never `lock`, block, or call `.Result` on anything; the engine is single-threaded per agent and re-entrancy is the model.

## The host

`IJsHost` (public, frozen) is the only way out. A built-in that needs the time, randomness, the locale, the zone, a module or output asks `Agent.Current.Host`: `CurrentTimeMs()` (Date), `MonotonicMs()` (limits, `performance.now`), `NextRandom()` (`Math.random`), `DefaultLocale`, `TimeZoneId`, `ResolveModule`, `Print`, `JobEnqueued`, `PromiseRejectionTracker`, `InitializeImportMeta`, `WantsWeakCollection`. Never call `DateTime.Now`, `Stopwatch`, `Random` or the environment yourself; `HostDefaults.cs` is the one file that may. Anything new that is nondeterministic becomes a new `IJsHost` member with a default in `DefaultHost` (additive, so existing hosts keep compiling) and a line here.

Promise jobs go through `Agent.EnqueueJob(Action)`; never run a reaction synchronously. `WeakRef` and `FinalizationRegistry` observations are scheduled by the engine through the job queue, never by GC timing.

### Wording that names an object or a value

Every row below was recorded from Node v24 (`testdata/errors/cases.txt`, ids `iter-*` and `fnstr-*`) and is compared with the engine on each test run.

- **Object label** (`Ops.ObjectLabel`), used by `Cannot delete property 'k' of L`, `Cannot set property k of L which has only a getter` and, inside quotes, `Cannot assign to read only property 'k' of object 'L'`:
  a function is its `Function.prototype.toString` text (and the message says `function '...'` instead of `object '...'`); an Error is `Name: message`; an array, String/Number/Boolean/Symbol/BigInt wrapper, Date, RegExp or typed array is `[object Class]`; anything else is `#<C>` where C is the name of the constructor function found by reading `constructor` along the prototype chain without running script (a script function's own declared name wins over a redefined `name`), or `[object Object]` when there is none (null prototype, `constructor` not a function). A Proxy is `#<Object>`.
- **Store to a string primitive** (strict): `length` and indices below the length give `Cannot assign to read only property 'k' of string 's'`; any other key gives `Cannot create property 'k' on string 's'`.
- **`Object.defineProperty` on a non-extensible object** adding a new key: `Cannot define property k, object is not extensible`; any other refusal: `Cannot redefine property: k`.
- **Value kind** (`Ops.KindText`): `undefined`, `object null`, `symbol`, `bigint`, `function`, `object`, `string "s"`, `number 5`, `boolean true`. Used by `X is not iterable (cannot read property Symbol(Symbol.iterator))` from built-ins, `yield*`, array-pattern parameters and assignment patterns, and by `X is not a function` when `GetMethod` finds a non-callable (`Symbol.toPrimitive`, `Symbol.hasInstance`, `Symbol.asyncIterator`).
- **Callee text** in `X is not a function`, `X is not a constructor` and the `X is not iterable` forms below is the expression printed from the syntax tree, not the source: names, `this`, `a.b`, `a?.b`, `this[#p]`; a string key prints as `.key`, another key as `[key]`; a call as `f(...)` (only `f` inside a failed iteration); a binary, logical, comma, unary or update expression in parentheses with single spaces (`(a || b)`, `(x , y)`, `(!z)`, `(++i)`), left chains of one operator flattened (`(a + b + c)`); arithmetic on number and string literals already worked out (`1 + 2` prints `3`); an assignment as its target; a conditional as `(intermediate value)` three times; `[a,b]`; `{(intermediate value)}` once per property; a template as its substitutions one after another; strings in quotes; and `(intermediate value)` for functions, classes, `new`, `await`, `yield`, `super`, big integers and a parenthesized optional chain. Past 64 levels or about 1,000 characters the rest reads `(intermediate value)`.
- **A call that is itself the operand** of `for-of`, array spread or an array pattern reads `f is not a function or its return value is not iterable` when `f` is not a function (`f(...)` and `not async iterable` for `for await`; under `yield*`, `yield* (intermediate value) is not iterable`).
- **Source text** in `X is not iterable` for `for-of`, spread and declaration initializers is the printed operand. A declaration names only a name, a literal, `this`, an object literal, a unary expression or `new.target` that is not parenthesized; any other initializer, and every nested or assignment pattern, uses the value kind instead. A nullish spread argument in a call reads `X is not iterable (cannot read property undefined)` (`null` for null); a non-iterable non-nullish one reads `Spread syntax requires ...iterable[Symbol.iterator] to be a function`.
- **`Array.from`** with a `Symbol.iterator` that is neither nullish nor callable: `%Array%.from requires that the property of the first argument, items[Symbol.iterator], when exists, be a function`.
- **`Function.prototype.toString`**: script functions give their source; native functions `function name() { [native code] }` with the name they were created with (a later `name` redefinition is not shown; getters read `get size`, symbol-named ones `[Symbol.replace]`); bound functions, Proxies with a callable target and the revoker give `function () { [native code] }`; a Proxy with a non-callable target throws TypeError. The `at` frame of a call on a Proxy receiver names the type `Proxy`.

### Weak-reference collection points

Every `WeakRef` and `FinalizationRegistry` target is held strongly until a collection point. From its first point on it is held weakly, the runtime's own collections reclaim it once nothing else refers to it (`[[KeptAlive]]` keeps a target dereferenced in the current job), and it is declared dead at a later point or by the `deref()` that finds it gone. Both are recorded, so a script never sees the collector's timing except as an event in the log. Two things create a point:

- A script calling `$262.gc()` (the conformance host).
- The host, through `IJsHost.WantsWeakCollection()`. The engine asks it once per job-queue drain (`Agent.RunJobs`, which ends every `Evaluate`, `EvaluateModule` and `RunJobs` entry call), after the last job and the idle hook, and only if a weak target has ever been created. On true it runs a collection point, then drains any cleanup jobs that queued. The interface default is false, so a custom host that does nothing keeps the old behaviour.

`DefaultHost` (so the CLI too) answers true once the process has allocated `WeakCollectionGrowthBytes` since its last yes (protected virtual; default 32 MiB, or a quarter of the managed heap when that is more); its first answer is no and starts the count. A long run that creates weak targets therefore releases them as it allocates and not at all while it does not. The figure is the host's, so it lives in `HostDefaults.cs`.

What a point does. It never blocks on the whole heap, which takes time in proportion to what is alive (hundreds of milliseconds at a few hundred megabytes). It releases every target to the collector and declares whatever has been reclaimed by then, without forcing a collection of the young generations (doing so promotes whatever is in flight before its time, and costs more than the earlier release saves); while weak targets remain it calls `IJsHost.CollectForWeakReferences()` once the process has allocated, since the last full collection, 256 MiB or twice what the heap then held, whichever is more. The default asks for a background collection, which still stops the threads for its first marking, for a long time on a large heap; a host that manages collections itself can override it, to do nothing or to collect when idle. A process with concurrent collection turned off is left to the runtime's own full collections. So memory held only through weak references is released at this pace: a young target at the first point after the runtime next collects the young generations, an old one at the first point after the next full collection (the runtime's, or the one asked for), with its registry callback run at the point that finds it. `$262.gc()` collects the whole heap, blocking, and declares everything unreachable dead at once. An engine that has made no weak target does nothing at all.

Replay: the question is not logged. A yes is followed by the usual `Weak` event (written by the collection point itself, with the dead ids), and nothing but the tag of the next entry call follows a drain, so a replaying host answers yes exactly when the next event is `Weak`. The record log is version 2 (`docs/record-log.md`); this rule is unchanged. A `deref()` that finds its target reclaimed logs `WeakDeref` with the number of the call, and a replay, which holds every target strongly, kills the target at that call. A host that records for itself does the same through `IJsHost.WeakTargetDerefCollected` and `ReplayWeakDeref`.

`EngineLimits` (public, frozen): `Fuel` (default 4e9 steps), `MaxAllocatedBytes` (2 GiB), `WallClockMs` (none), `MaxCallDepth` (10,000, catchable RangeError), `MaxNativeDepth` (none; uncatchable), `MaxStringLength`. A new limit is a new property with a default.

## Tests for a built-in area

Scripts run through `ScriptEngine.Evaluate`. Write a handful of xUnit tests under `tests/OneEcma.Tests/` for behaviour that could plausibly break, and run the matching test262 directory through `tools/OneEcma.Test262` (see `tools/test262/`). Failures you do not fix go into `tools/test262/documented-engine.txt` under your area name, with the reason.
