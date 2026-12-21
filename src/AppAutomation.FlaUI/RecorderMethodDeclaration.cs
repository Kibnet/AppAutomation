using System.Reflection;
using System.Runtime.CompilerServices;
using AppAutomation.Abstractions;

namespace AppAutomation.FlaUI;

internal static class RecorderMethodDeclaration
{
    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static |
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    internal static MethodInfo Find(Type type, string name)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (type.IsGenericType && !type.IsGenericTypeDefinition)
            throw new ArgumentException("Register the generic definition, not a closed type.", nameof(type));
        var method = type.GetMethod(name, 0, Declared, null, Type.EmptyTypes, null);
        if (method is null || !IsEligible(method))
            throw new ArgumentException("Expected a declared non-virtual parameterless void/Task helper, not a test or hook.", nameof(name));
        return method;
    }

    // Keep the exact annotated overload: looking it up by name could grant a different helper.
    internal static IEnumerable<MethodInfo> Marked(Type type) =>
        type.GetMethods(Declared).Where(method =>
            method.IsDefined(typeof(RecorderMethodAttribute), inherit: false) && IsEligible(method));

    private static bool IsEligible(MethodInfo method) =>
        !method.IsGenericMethod && method.GetParameters().Length == 0 &&
        !method.IsSpecialName && !method.IsVirtual && !method.IsAbstract &&
        (method.ReturnType == typeof(void) || method.ReturnType == typeof(Task)) &&
        !(method.ReturnType == typeof(void) && method.IsDefined(typeof(AsyncStateMachineAttribute))) &&
        method.GetMethodBody() is not null &&
        !method.CustomAttributes.Any(attribute => IsExcluded(attribute.AttributeType));

    private static bool IsExcluded(Type? type)
    {
        for (; type != null; type = type.BaseType)
            if (RecorderMethodId.IsTestAttribute(type.Name) || type == typeof(System.Diagnostics.ConditionalAttribute))
                return true;
        return false;
    }

    internal static MethodInfo? Bind(Type scenario, Type declared, Type implementation, MethodInfo method)
    {
        if (!CanCall(scenario, declared, method)) return null;
        var owner = RecorderMethodHost.RequireAncestor(implementation, method.DeclaringType!);
        return (MethodInfo)owner.GetMemberWithSameMetadataDefinitionAs(method);
    }

    private static bool CanCall(Type scenario, Type declared, MethodInfo method)
    {
        if (scenario == declared) return true;
        if (!IsAccessible(method, scenario)) return false;

        // Only declarations between the authoring destination and the selected base affect C# lookup.
        // Overloads with required arguments cannot intercept a zero-argument call.
        for (var type = scenario; type != declared; type = type.BaseType!)
        {
            foreach (var member in type.GetMember(method.Name, Declared))
            {
                if (member is not MethodInfo candidate) return false;
                if (candidate.IsGenericMethod || type != scenario && !IsAccessible(candidate, scenario)) continue;
                if (candidate.GetParameters().All(parameter => parameter.IsOptional ||
                    parameter.IsDefined(typeof(ParamArrayAttribute)) ||
                    parameter.CustomAttributes.Any(attribute =>
                        attribute.AttributeType.FullName == "System.Runtime.CompilerServices.ParamCollectionAttribute")))
                    return false;
            }
        }
        return true;
    }

    private static bool IsAccessible(MethodInfo method, Type scenario) =>
        method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly ||
        ((method.IsAssembly || method.IsFamilyAndAssembly) && method.DeclaringType!.Assembly == scenario.Assembly);
}
