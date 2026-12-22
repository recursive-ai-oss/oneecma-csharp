namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>The utility and decorator types the TypeScript handbook documents. <c>intrinsic</c> ones are computed by the checker.</summary>
internal static partial class LibSource
{
    private const string Utilities = """
        type Partial<T> = { [P in keyof T]?: T[P] };
        type Required<T> = { [P in keyof T]-?: T[P] };
        type Readonly<T> = { readonly [P in keyof T]: T[P] };
        type Pick<T, K extends keyof T> = { [P in K]: T[P] };
        type Record<K extends keyof any, T> = { [P in K]: T };
        type Exclude<T, U> = T extends U ? never : T;
        type Extract<T, U> = T extends U ? T : never;
        type Omit<T, K extends keyof any> = Pick<T, Exclude<keyof T, K>>;
        type NonNullable<T> = T extends null | undefined ? never : T;
        type NoInfer<T> = T;
        type ReturnType<T extends (...args: any) => any> = intrinsic;
        type Parameters<T extends (...args: any) => any> = intrinsic;
        type InstanceType<T extends abstract new (...args: any) => any> = intrinsic;
        type ConstructorParameters<T extends abstract new (...args: any) => any> = intrinsic;
        type ThisParameterType<T> = intrinsic;
        type OmitThisParameter<T> = intrinsic;
        type Awaited<T> = intrinsic;
        type Uppercase<S extends string> = intrinsic;
        type Lowercase<S extends string> = intrinsic;
        type Capitalize<S extends string> = intrinsic;
        type Uncapitalize<S extends string> = intrinsic;

        type ClassDecorator = <TFunction extends Function>(target: TFunction) => TFunction | void;
        type PropertyDecorator = (target: Object, propertyKey: string | symbol) => void;
        type MethodDecorator = <T>(target: Object, propertyKey: string | symbol, descriptor: TypedPropertyDescriptor<T>) => TypedPropertyDescriptor<T> | void;
        type ParameterDecorator = (target: Object, propertyKey: string | symbol | undefined, parameterIndex: number) => void;

        interface DecoratorContext { readonly kind: string; readonly name: string | symbol | undefined; readonly static?: boolean; readonly private?: boolean; metadata?: object; addInitializer?(initializer: () => void): void; }
        interface ClassMemberAccess<This, Value> { has(object: This): boolean; get(object: This): Value; set(object: This, value: Value): void; }
        interface ClassDecoratorContext<Class = any> extends DecoratorContext {
          readonly kind: "class"; readonly name: string | undefined; addInitializer(initializer: (this: Class) => void): void;
        }
        interface ClassMethodDecoratorContext<This = unknown, Value = any> extends DecoratorContext {
          readonly kind: "method"; readonly name: string | symbol; readonly static: boolean; readonly private: boolean;
          readonly access: ClassMemberAccess<This, Value>; addInitializer(initializer: (this: This) => void): void;
        }
        interface ClassGetterDecoratorContext<This = unknown, Value = any> extends DecoratorContext {
          readonly kind: "getter"; readonly name: string | symbol; readonly static: boolean; readonly private: boolean;
          readonly access: ClassMemberAccess<This, Value>; addInitializer(initializer: (this: This) => void): void;
        }
        interface ClassSetterDecoratorContext<This = unknown, Value = any> extends DecoratorContext {
          readonly kind: "setter"; readonly name: string | symbol; readonly static: boolean; readonly private: boolean;
          readonly access: ClassMemberAccess<This, Value>; addInitializer(initializer: (this: This) => void): void;
        }
        interface ClassFieldDecoratorContext<This = unknown, Value = any> extends DecoratorContext {
          readonly kind: "field"; readonly name: string | symbol; readonly static: boolean; readonly private: boolean;
          readonly access: ClassMemberAccess<This, Value>; addInitializer(initializer: (this: This) => void): void;
        }
        interface ClassAccessorDecoratorContext<This = unknown, Value = any> extends DecoratorContext {
          readonly kind: "accessor"; readonly name: string | symbol; readonly static: boolean; readonly private: boolean;
          readonly access: ClassMemberAccess<This, Value>; addInitializer(initializer: (this: This) => void): void;
        }
        interface ClassAccessorDecoratorTarget<This, Value> { get(this: This): Value; set(this: This, value: Value): void; }
        interface ClassAccessorDecoratorResult<This, Value> { get?(this: This): Value; set?(this: This, value: Value): void; init?(this: This, value: Value): Value; }

        """;
}
