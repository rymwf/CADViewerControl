namespace MAS.DxfViewer3D
{
    /// <summary>Describes the outcome of loading a DXF file.</summary>
    public enum DxfLoadStatus
    {
        Success,
        PartialSuccess,
        Failed
    }

    /// <summary>Identifies why an entity could not be imported.</summary>
    public enum DxfLoadIssueKind
    {
        UnsupportedEntity,
        ConversionFailed,
        MissingExternalResource,
        StyleDegraded
    }

    /// <summary>Diagnostic information for a skipped or partially imported entity.</summary>
    public sealed record DxfLoadIssue(
        string EntityType,
        string? EntityHandle,
        DxfLoadIssueKind Kind,
        string Message);

    /// <summary>Immutable status and diagnostics returned by <see cref="CADViewerControl.LoadDxf"/>.</summary>
    public sealed class DxfLoadResult
    {
        private readonly IReadOnlyList<DxfLoadIssue> issues;

        public DxfLoadStatus Status { get; }

        /// <summary>Number of top-level model-space entities that produced geometry.</summary>
        public int LoadedEntityCount { get; }

        /// <summary>Number of top-level model-space entities that produced no geometry.</summary>
        public int SkippedEntityCount { get; }

        /// <summary>Entity conversion diagnostics, including failures inside block inserts.</summary>
        public IReadOnlyList<DxfLoadIssue> Issues => issues;

        /// <summary>File-level or GPU-upload error, if the load failed.</summary>
        public string? ErrorMessage { get; }

        internal DxfLoadResult(
            DxfLoadStatus status,
            int loadedEntityCount = 0,
            int skippedEntityCount = 0,
            IEnumerable<DxfLoadIssue>? issues = null,
            string? errorMessage = null)
        {
            Status = status;
            LoadedEntityCount = loadedEntityCount;
            SkippedEntityCount = skippedEntityCount;
            this.issues = Array.AsReadOnly(issues?.ToArray() ?? []);
            ErrorMessage = errorMessage;
        }

        internal DxfLoadResult WithFailure(string message)
        {
            return new DxfLoadResult(
                DxfLoadStatus.Failed,
                LoadedEntityCount,
                SkippedEntityCount,
                issues,
                message);
        }
    }
}

namespace MAS.DxfViewer3D.Load
{
    internal sealed record DxfLoadOutcome(MAS.DxfViewer3D.Scene.Scene? Scene, DxfLoadResult Result);
}
