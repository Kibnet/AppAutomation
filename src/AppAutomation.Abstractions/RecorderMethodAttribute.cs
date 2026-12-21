namespace AppAutomation.Abstractions;

/// <summary>
/// Allows a trusted Recorder host to run this helper during recording for registered
/// scenarios that can call it. The same eligibility checks apply as for an explicit Allow.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class RecorderMethodAttribute : Attribute;
