// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Load
{
    internal readonly record struct DxfLoadRequest(int Generation, CancellationToken Token);

    /// <summary>Owns cancellation and supersession for CPU-side DXF load requests.</summary>
    internal sealed class DxfLoadCoordinator : IDisposable
    {
        private CancellationTokenSource? activeLoad;
        private int generation;
        private bool disposed;

        internal DxfLoadRequest Begin(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            CancelPending();
            activeLoad = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            return new DxfLoadRequest(generation, activeLoad.Token);
        }

        internal bool IsCurrent(DxfLoadRequest request) => !disposed && request.Generation == generation;

        // Completion still needs IsCurrent to raise LoadCompleted, but queued progress must stop here.
        internal bool CanCommit(DxfLoadRequest request) =>
            activeLoad != null && IsCurrent(request) && !request.Token.IsCancellationRequested;

        internal void Complete(DxfLoadRequest request)
        {
            if (request.Generation != generation || activeLoad == null)
                return;
            activeLoad.Dispose();
            activeLoad = null;
        }

        internal void CancelPending()
        {
            generation++;
            if (activeLoad == null)
                return;

            try
            {
                activeLoad.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            activeLoad.Dispose();
            activeLoad = null;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            CancelPending();
            disposed = true;
        }
    }
}
