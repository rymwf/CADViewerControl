// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
{
    /// <summary>Describes the outcome of loading a DXF file or stream.</summary>
    public enum DxfLoadStatus
    {
        /// <summary>The drawing loaded and uploaded with no reported issues.</summary>
        Success,
        /// <summary>The drawing loaded and uploaded with one or more entity/resource warnings.</summary>
        PartialSuccess,
        /// <summary>The drawing failed to load or upload; any previous drawing remains displayed.</summary>
        Failed,
        /// <summary>The load was cancelled before committing to the viewport.</summary>
        Cancelled,
        /// <summary>The load was superseded by a newer load request before committing.</summary>
        Superseded
    }

    /// <summary>Machine-readable error classification for <see cref="DxfLoadResult"/>.</summary>
    public enum DxfLoadErrorCode
    {
        /// <summary>No error occurred.</summary>
        None,
        /// <summary>The control has not been initialized yet.</summary>
        NotInitialized,
        /// <summary>A synchronous load was called off the control's Dispatcher thread.</summary>
        WrongThread,
        /// <summary>The supplied file path or stream argument was invalid.</summary>
        InvalidInput,
        /// <summary>The requested DXF file does not exist.</summary>
        FileNotFound,
        /// <summary>The input is not a supported DXF file format.</summary>
        UnsupportedFormat,
        /// <summary>An ASCII DXF header did not contain an <c>$ACADVER</c> version marker.</summary>
        MissingVersionHeader,
        /// <summary>The DXF version is outside the supported range.</summary>
        UnsupportedVersion,
        /// <summary>ACadSharp failed to parse the DXF content.</summary>
        ParseFailed,
        /// <summary>Uploading converted geometry to the GPU failed.</summary>
        GpuUploadFailed,
        /// <summary>The load request was cancelled before commit.</summary>
        Cancelled,
        /// <summary>The load request was superseded by a newer request.</summary>
        Superseded,
        /// <summary>An unexpected error occurred during loading.</summary>
        UnexpectedError
    }

    /// <summary>Identifies why an entity could not be imported.</summary>
    public enum DxfLoadIssueKind
    {
        /// <summary>The DXF entity type is not supported by the viewer.</summary>
        UnsupportedEntity,
        /// <summary>Converting the DXF entity into viewer geometry failed.</summary>
        ConversionFailed,
        /// <summary>An external resource referenced by the entity could not be found.</summary>
        MissingExternalResource,
        /// <summary>The entity rendered with a documented visual degradation or fallback.</summary>
        StyleDegraded
    }

    /// <summary>Diagnostic information for a skipped or partially imported entity.</summary>
    public sealed record DxfLoadIssue(
        string EntityType,
        string? EntityHandle,
        DxfLoadIssueKind Kind,
        string Message);

    /// <summary>Immutable status and diagnostics returned by <see cref="CADViewerControl.LoadDxf(string)"/> and stream/async overloads.</summary>
    public sealed class DxfLoadResult
    {
        private readonly IReadOnlyList<DxfLoadIssue> issues;

        /// <summary>Overall outcome status of the load operation.</summary>
        public DxfLoadStatus Status { get; }

        /// <summary>Machine-readable failure/cancellation classification, or <see cref="DxfLoadErrorCode.None"/> on success.</summary>
        public DxfLoadErrorCode ErrorCode { get; }

        /// <summary>True when the new drawing committed (<see cref="DxfLoadStatus.Success"/> or <see cref="DxfLoadStatus.PartialSuccess"/>).</summary>
        public bool IsSuccess => Status is DxfLoadStatus.Success or DxfLoadStatus.PartialSuccess;

        /// <summary>Number of top-level model-space entities that produced geometry.</summary>
        public int LoadedEntityCount { get; }

        /// <summary>Number of top-level model-space entities that produced no geometry.</summary>
        public int SkippedEntityCount { get; }

        /// <summary>Entity conversion diagnostics, including failures inside block inserts.</summary>
        public IReadOnlyList<DxfLoadIssue> Issues => issues;

        /// <summary>File-level or GPU-upload error, if the load did not succeed.</summary>
        public string? ErrorMessage { get; }

        internal DxfLoadResult(
            DxfLoadStatus status,
            int loadedEntityCount = 0,
            int skippedEntityCount = 0,
            IEnumerable<DxfLoadIssue>? issues = null,
            string? errorMessage = null,
            DxfLoadErrorCode errorCode = DxfLoadErrorCode.None)
        {
            Status = status;
            ErrorCode = errorCode == DxfLoadErrorCode.None
                ? status switch
                {
                    DxfLoadStatus.Cancelled => DxfLoadErrorCode.Cancelled,
                    DxfLoadStatus.Superseded => DxfLoadErrorCode.Superseded,
                    DxfLoadStatus.Failed => DxfLoadErrorCode.UnexpectedError,
                    _ => DxfLoadErrorCode.None
                }
                : errorCode;
            LoadedEntityCount = loadedEntityCount;
            SkippedEntityCount = skippedEntityCount;
            this.issues = Array.AsReadOnly(issues?.ToArray() ?? []);
            ErrorMessage = errorMessage;
        }

        internal DxfLoadResult WithFailure(string message, DxfLoadErrorCode errorCode = DxfLoadErrorCode.GpuUploadFailed)
        {
            return new DxfLoadResult(
                DxfLoadStatus.Failed,
                LoadedEntityCount,
                SkippedEntityCount,
                issues,
                message,
                errorCode);
        }
    }
}

namespace CadViewer3D.Load
{
    /// <summary>CPU-side stage timings and counters for a single <see cref="DXFLoader.Load(string, CancellationToken, IReadOnlyList{string}?, HatchGradientShiftOptions?, Action{DxfLoadProgressEventArgs}?, FontOptions?, int, IPdfUnderlayRenderer?, bool)"/> call.</summary>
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
