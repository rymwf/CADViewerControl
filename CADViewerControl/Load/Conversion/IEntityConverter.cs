using ACadSharp.Entities;
using SceneGraph = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Load
{
    internal interface IEntityConverter
    {
        bool TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context);
    }
}