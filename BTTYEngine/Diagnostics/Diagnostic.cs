using System;
using System.Collections.Generic;
using System.Linq;

namespace BTTYEngine.Diagnostics
{
    public enum Severity { Info, Warning, Error }

    /// <summary>One problem found while loading or validating data. Code is stable (for tests and tools), Path locates it.</summary>
    public readonly record struct Diagnostic(Severity Severity, string Code, string Message, string Path = "")
    {
        public override string ToString() =>
            string.IsNullOrEmpty(Path) ? $"{Severity} {Code}: {Message}" : $"{Severity} {Code}: {Message} ({Path})";
    }

    /// <summary>A value (null when loading failed) plus everything found on the way. Loaders never throw for bad data.</summary>
    public sealed class LoadResult<T> where T : class
    {
        public T Value { get; }
        public IReadOnlyList<Diagnostic> Diagnostics { get; }
        public bool Ok => Value != null && !Diagnostics.Any(d => d.Severity == Severity.Error);

        public LoadResult(T value, IReadOnlyList<Diagnostic> diagnostics)
        {
            Value = value;
            Diagnostics = diagnostics ?? Array.Empty<Diagnostic>();
        }
    }
}
