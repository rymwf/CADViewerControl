// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
{
    public enum DxfLoadProgressStage
    {
        ReadingFile,
        ConvertingEntities,
        FinalizingScene,
        UploadingToGpu
    }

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

        public string FilePath { get; }

        public DxfLoadProgressStage Stage { get; }

        /// <summary>Entity space being processed: Model or a paper-space layout name.</summary>
        public string Context { get; }

        /// <summary>Entities completed in the current space.</summary>
        public int CurrentEntity { get; }

        /// <summary>Entities in the current space.</summary>
        public int TotalEntities { get; }

        public bool IsIndeterminate =>
            Stage != DxfLoadProgressStage.ConvertingEntities || TotalEntities <= 0;

        /// <summary>Completion percentage for the current entity-conversion space, or zero for indeterminate stages.</summary>
        public double Percentage => IsIndeterminate
            ? 0
            : Math.Clamp(CurrentEntity * 100.0 / TotalEntities, 0, 100);
    }

    public sealed class DxfLoadCompletedEventArgs : EventArgs
    {
        internal DxfLoadCompletedEventArgs(string filePath, DxfLoadResult result)
        {
            FilePath = filePath;
            Result = result;
        }

        public string FilePath { get; }

        public DxfLoadResult Result { get; }
    }
}
