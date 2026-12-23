using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace TalosStep.VisualStudio.InProc.Tests;

/// <summary>
/// An object for a large interface of Visual Studio, of which a test needs two or three members. COM needs a real class, so a proxy of the
/// runtime is not enough.
/// </summary>
public abstract class Stub
{
    private static readonly ModuleBuilder _module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Stubs"), AssemblyBuilderAccess.Run).DefineDynamicModule("Stubs");
    private static readonly Dictionary<Type, Type> _types = [];

    private Func<string, object?[], object?> answer = (_, _) => null;

    /// <summary>Creates the object. A member without an answer returns the default value.</summary>
    public static T Of<T>(Func<string, object?[], object?> answer)
        where T : class
    {
        Stub made;
        lock (_types)
        {
            if (!_types.TryGetValue(typeof(T), out Type? type))
            {
                _types[typeof(T)] = type = Build(typeof(T));
            }

            made = (Stub)Activator.CreateInstance(type);
        }

        made.answer = answer;
        return (T)(object)made;
    }

    /// <summary>The generated members call it.</summary>
    public object? Ask(string name, object?[] arguments) => answer(name, arguments);

    /// <summary>The generated members convert the answer with it.</summary>
    public static T Convert<T>(object? value) => value is null ? default! : (T)value;

    private static Type Build(Type contract)
    {
        TypeBuilder type = _module.DefineType(contract.Name + "Stub", TypeAttributes.Public | TypeAttributes.Class, typeof(Stub));
        int number = 0;
        foreach (Type part in contract.GetInterfaces().Prepend(contract))
        {
            type.AddInterfaceImplementation(part);
            foreach (MethodInfo method in part.GetMethods())
            {
                Implement(type, method, number++);
            }
        }

        return type.CreateType();
    }

    private static void Implement(TypeBuilder type, MethodInfo contract, int number)
    {
        ParameterInfo[] parameters = contract.GetParameters();
        MethodBuilder method = type.DefineMethod(
            $"{contract.Name}{number}",
            MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig,
            contract.ReturnType,
            [.. parameters.Select(item => item.ParameterType)]);
        ILGenerator code = method.GetILGenerator();
        code.Emit(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Ldstr, contract.Name);
        code.Emit(OpCodes.Ldc_I4, parameters.Length);
        code.Emit(OpCodes.Newarr, typeof(object));
        foreach (ParameterInfo parameter in parameters.Where(item => !item.ParameterType.IsByRef))
        {
            code.Emit(OpCodes.Dup);
            code.Emit(OpCodes.Ldc_I4, parameter.Position);
            code.Emit(OpCodes.Ldarg, (short)(parameter.Position + 1));
            code.Emit(OpCodes.Box, parameter.ParameterType);
            code.Emit(OpCodes.Stelem_Ref);
        }

        code.Emit(OpCodes.Call, typeof(Stub).GetMethod(nameof(Ask))!);
        if (contract.ReturnType == typeof(void))
        {
            code.Emit(OpCodes.Pop);
        }
        else
        {
            code.Emit(OpCodes.Call, typeof(Stub).GetMethod(nameof(Convert))!.MakeGenericMethod(contract.ReturnType));
        }

        code.Emit(OpCodes.Ret);
        type.DefineMethodOverride(method, contract);
    }
}
