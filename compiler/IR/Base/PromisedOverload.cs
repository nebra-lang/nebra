namespace Nebra.IR;

/// <summary>
/// The overload of the method <paramref name="Name"/> of a class that a call through <paramref name="Contract"/> with
/// arguments for <paramref name="Signature"/> runs: the one <paramref name="Owner"/> declares at <paramref name="Index"/>.
/// </summary>
public sealed record PromisedOverload(string Name, bool IsStatic, InterfaceType Contract, FunctionType Signature, ClassType Owner, int Index);
