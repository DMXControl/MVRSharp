using System;

namespace MVRSharp.Serialization
{
    /// <summary>How serious a <see cref="MvrDiagnostic"/> is.</summary>
    public enum MvrDiagnosticSeverity
    {
        /// <summary>Something the library does not know and kept, e.g. a vendor-specific XML element.</summary>
        Info,

        /// <summary>The file deviates from the spec, but a sensible value could be used.</summary>
        Warning,

        /// <summary>The file is broken, e.g. an unparsable value or a missing file.</summary>
        Error
    }

    /// <summary>A problem found while reading or validating an MVR file.</summary>
    public sealed class MvrDiagnostic
    {
        public MvrDiagnosticSeverity Severity { get; }
        public string Message { get; }

        /// <summary>Where the problem is, e.g. <c>Fixture[Spot 1]/Matrix</c>.</summary>
        public string? Location { get; }

        /// <summary>1-based line in GeneralSceneDescription.xml, when known.</summary>
        public int? Line { get; }

        public MvrDiagnostic(MvrDiagnosticSeverity severity, string message, string? location = null, int? line = null)
        {
            Severity = severity;
            Message = message ?? throw new ArgumentNullException(nameof(message));
            Location = location;
            Line = line;
        }

        public override string ToString() =>
            $"{Severity}: {Message}{(Location != null ? $" at {Location}" : "")}{(Line != null ? $" (line {Line})" : "")}";
    }

    /// <summary>Thrown in strict mode on the first error, and for files that cannot be read at all.</summary>
    public sealed class MvrReadException : Exception
    {
        /// <summary>The diagnostic that caused the exception, if any.</summary>
        public MvrDiagnostic? Diagnostic { get; }

        public MvrReadException(MvrDiagnostic diagnostic) : base(diagnostic.ToString())
        {
            Diagnostic = diagnostic;
        }

        public MvrReadException(string message, Exception? innerException = null) : base(message, innerException)
        {
        }
    }

    /// <summary>Options for reading MVR files.</summary>
    public sealed class MvrReadOptions
    {
        /// <summary>Throw an <see cref="MvrReadException"/> on the first error instead of collecting it. Off by default.</summary>
        public bool Strict { get; set; }
    }
}
