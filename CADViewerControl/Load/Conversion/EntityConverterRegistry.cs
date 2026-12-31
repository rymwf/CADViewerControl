// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp.Entities;
using SceneGraph = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Load
{
    internal sealed class EntityConverterRegistry
    {
        internal static EntityConverterRegistry Default { get; } = new(
            new MeshEntityConverter(),
            new TextEntityConverter(),
            new MTextEntityConverter(),
            new DimensionEntityConverter(),
            new ShapeEntityConverter(),
            new CurveEntityConverter(),
            new InfiniteLineConverter(),
            new TableEntityConverter(),
            new BlockEntityConverter());

        private readonly IEntityConverter[] _converters;

        private EntityConverterRegistry(params IEntityConverter[] converters)
        {
            _converters = converters;
        }

        internal EntityConversionStatus TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context)
        {
            foreach (var converter in _converters)
            {
                var status = converter.TryConvert(scene, entity, sourceEntity, context);
                if (status != EntityConversionStatus.NotHandled)
                    return status;
            }

            return EntityConversionStatus.NotHandled;
        }
    }
}