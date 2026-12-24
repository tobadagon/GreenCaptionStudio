using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Marks a test that touches the real system (real processes, UI Automation,
/// the registry or Sandboxie) so it only runs when the
/// <c>CAPTIONSTUDIO_REALSYSTEM</c> environment variable is set to <c>1</c>.
/// Tests using this attribute must also carry
/// <c>[Trait("Category", "RealSystem")]</c> so they can be filtered out of the
/// normal test run.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class RealSystemFactAttribute : FactAttribute
{
    /// <summary>
    /// Name of the environment variable that gates real-system tests.
    /// </summary>
    public const string VariableName = "CAPTIONSTUDIO_REALSYSTEM";

    /// <summary>
    /// Returns <c>null</c> only when <paramref name="value"/> is exactly
    /// <c>"1"</c>; otherwise returns a short reason naming
    /// <see cref="VariableName"/>.
    /// </summary>
    /// <param name="value">The current value of the gating environment variable.</param>
    /// <returns><c>null</c> when the test may run, else the skip reason.</returns>
    public static string? GetSkipReason(string? value) =>
        value == "1"
            ? null
            : $"Skipped: set the {VariableName} environment variable to 1 to run this real-system test.";

    /// <summary>
    /// Creates the attribute, setting <see cref="FactAttribute.Skip"/> from the
    /// current value of the <see cref="VariableName"/> environment variable.
    /// </summary>
    public RealSystemFactAttribute() =>
        Skip = GetSkipReason(Environment.GetEnvironmentVariable(VariableName));
}