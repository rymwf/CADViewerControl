// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using Xunit;

namespace CADViewerControl.Tests;

/// <summary>
/// Gates fixture-backed tests: when external assets are absent, the collection is skipped.
/// </summary>
[CollectionDefinition(nameof(ExternalAssetsCollection))]
public sealed class ExternalAssetsCollection : ICollectionFixture<ExternalAssetsFixture>
{
}

public sealed class ExternalAssetsFixture
{
    public ExternalAssetsFixture()
    {
        if (!TestAssets.Available)
            throw new SkipException(TestAssets.MissingExamplesMessage);
    }
}
