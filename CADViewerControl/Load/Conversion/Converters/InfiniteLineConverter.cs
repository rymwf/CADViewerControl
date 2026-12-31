// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Extensions;
using ACadSharp.Tables;
using CSMath;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;

namespace CadViewer3D.Load
{

    internal sealed class InfiniteLineConverter : IEntityConverter
    {
        public EntityConversionStatus TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity switch
            {
                Ray ray => ConvertRay(scene, ray, sourceEntity, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                XLine xline => ConvertXLine(scene, xline, sourceEntity, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                _ => EntityConversionStatus.NotHandled
            };

                private static bool ConvertRay(SceneGraph scene, Ray ray, Entity rootEntity, LoadContext context)
        {
            context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                ray, rootEntity, context.CurrentSceneEntityId, context.CurrentEntityHandle,
                GeometryWriter.GetLayer(scene, ray.Layer?.Name), ray.StartPoint, ray.Direction, false,
                styleInheritance: context.CaptureBlockStyleInheritance ? context.CurrentBlockStyleInheritance : null));
            return true;
        }

                private static bool ConvertXLine(SceneGraph scene, XLine xline, Entity rootEntity, LoadContext context)
        {
            context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                xline, rootEntity, context.CurrentSceneEntityId, context.CurrentEntityHandle,
                GeometryWriter.GetLayer(scene, xline.Layer?.Name), xline.FirstPoint, xline.Direction, true,
                styleInheritance: context.CaptureBlockStyleInheritance ? context.CurrentBlockStyleInheritance : null));
            return true;
        }

    }
}
