// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
{
    /// <summary>Stages reported during asynchronous DXF loading.</summary>
    public enum DxfLoadProgressStage
    {
        /// <summary>Reading and parsing the DXF input.</summary>
        ReadingFile,
        /// <summary>Converting DXF entities into scene geometry.</summary>
        ConvertingEntities,
        /// <summary>Updating bounds, coalescing geometry, and building spatial indices.</summary>
        FinalizingScene,
        /// <summary>Uploading scene resources to OpenGL buffers on the Dispatcher thread.</summary>
        UploadingToGpu
    }

    /// <summary>Progress snapshot raised on the viewer Dispatcher during asynchronous DXF loading.</summary>
    public sealed class DxfLoadProgressEventArgs : EventArgs
    {
        internal DxfLoadProgressEventArgs(
            string filePath,
            DxfLoadProgressStage stage,
            string context,
            int currentEntity,
            int totalEntities)
        {
            FilePath = filePath;
            Stage = stage;
            Context = context;
            CurrentEntity = currentEntity;
            TotalEntities = totalEntities;
        }

        /// <summary>File path or stream display name associated with this load request.</summary>
        public string FilePath { get; }

        /// <summary>Current stage of the load operation.</summary>
        public DxfLoadProgressStage Stage { get; }

        /// <summary>Entity space being processed: Model or a paper-space layout name.</summary>
        public string Context { get; }

        /// <summary>Entities completed in the current space.</summary>
        public int CurrentEntity { get; }

        /// <summary>Entities in the current space.</summary>
        public int TotalEntities { get; }

        /// <summary>True when progress is indeterminate for the current stage.</summary>
        public bool IsIndeterminate =>
            Stage != DxfLoadProgressStage.ConvertingEntities || TotalEntities <= 0;

        /// <summary>Completion percentage for the current entity-conversion space, or zero for indeterminate stages.</summary>
        public double Percentage => IsIndeterminate
            ? 0
            : Math.Clamp(CurrentEntity * 100.0 / TotalEntities, 0, 100);
    }

    /// <summary>Event arguments raised when an asynchronous DXF load finishes.</summary>
    public sealed class DxfLoadCompletedEventArgs : EventArgs
    {
        internal DxfLoadCompletedEventArgs(string filePath, DxfLoadResult result)
        {
            FilePath = filePath;
            Result = result;
        }

        /// <summary>File path or stream display name associated with this load request.</summary>
        public string FilePath { get; }

        /// <summary>Final result and diagnostics of the load operation.</summary>
        public DxfLoadResult Result { get; }
    }
}
