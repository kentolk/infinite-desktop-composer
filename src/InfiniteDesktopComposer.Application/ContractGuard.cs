namespace InfiniteDesktopComposer.Application;

internal static class ContractGuard
{
    internal static Guid Id(Guid value, string name) => value != Guid.Empty
        ? value : throw new ArgumentException("An identity cannot be empty.", name);

    internal static string Text(string value, string name) => !string.IsNullOrWhiteSpace(value)
        ? value : throw new ArgumentException("Text cannot be empty or whitespace.", name);

    internal static string? OptionalText(string? value, string name) => value is null ? null : Text(value, name);

    internal static T Defined<T>(T value, string name) where T : struct, Enum => Enum.IsDefined(value)
        ? value : throw new ArgumentOutOfRangeException(name, "Unknown enum value.");
}
