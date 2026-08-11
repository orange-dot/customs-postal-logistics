namespace XrayChecks;

internal static class Check
{
    internal static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    internal static T Is<T>(object? value, string message)
    {
        if (value is T expected)
        {
            return expected;
        }
        throw new InvalidOperationException($"{message}; actual={value?.GetType().Name ?? "null"}");
    }
}
