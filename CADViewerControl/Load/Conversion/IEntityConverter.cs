// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp.Entities;
using SceneGraph = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Load
{
    internal enum EntityConversionStatus
    {
        NotHandled,
        NoGeometry,
        Converted
    }

    internal interface IEntityConverter
    {
        EntityConversionStatus TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context);
    }
}