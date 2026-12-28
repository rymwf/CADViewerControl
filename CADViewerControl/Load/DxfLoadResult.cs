// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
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

namespace CadViewer3D.Load
{
    /// <summary>CPU-side stage timings and counters for a single <see cref="DXFLoader.Load"/> call.</summary>
    internal sealed class DxfLoadProfile
    {
        public long ParseMilliseconds { get; init; }
        public long LayerSetupMilliseconds { get; init; }
        public long EntityConversionMilliseconds { get; init; }
        public long EntityRegistrationMilliseconds { get; init; }
        public long PropertyCaptureMilliseconds { get; init; }
        public long GeometryConversionMilliseconds { get; init; }
        public long InfiniteLineResolveMilliseconds { get; init; }
        public long MeshCoalesceMilliseconds { get; init; }
        public long SpatialIndexMilliseconds { get; init; }
        public long TotalMilliseconds { get; init; }
        public int VerticesWritten { get; init; }
        public int MeshCount { get; init; }
        public int InsertTemplateInstantiations { get; init; }
        public int InsertExplodeFallbacks { get; init; }
        public IReadOnlyDictionary<string, int> EntityTypeCounts { get; init; } =
            new Dictionary<string, int>();

        internal string FormatSummary()
        {
            var topTypes = EntityTypeCounts
                .OrderByDescending(pair => pair.Value)
                .Take(8)
                .Select(pair => $"{pair.Key}={pair.Value}");
            return
                $"DXF load profile: total={TotalMilliseconds}ms " +
                $"(parse={ParseMilliseconds}, layers={LayerSetupMilliseconds}, " +
                $"entities={EntityConversionMilliseconds} [register={EntityRegistrationMilliseconds}, " +
                $"properties={PropertyCaptureMilliseconds}, geometry={GeometryConversionMilliseconds}], " +
                $"infinite={InfiniteLineResolveMilliseconds}, " +
                $"coalesce={MeshCoalesceMilliseconds}, spatial={SpatialIndexMilliseconds}); " +
                $"verts={VerticesWritten}, meshes={MeshCount}, " +
                $"insertTemplate={InsertTemplateInstantiations}, insertExplode={InsertExplodeFallbacks}; " +
                $"types: {string.Join(", ", topTypes)}";
        }
    }

    internal sealed record DxfLoadOutcome(
        CadViewer3D.Scene.Scene? Scene,
        DxfLoadResult Result,
        DxfLoadProfile? Profile = null,
        IReadOnlyList<DxfLayoutSceneData>? Layouts = null,
        DxfActiveViewportData? ActiveViewport = null);
}
