using System.Diagnostics;
using OpenTK.Graphics.OpenGL;
using netDxf;
using System.Windows.Media.Animation;
using netDxf.GTE;
using System.Net.NetworkInformation;
using System.Windows.Controls;

namespace OpenTK.Wpf
{
    internal class DXFLoader
    {
        private static int PRECISION = 32;

        private static OpenTK.Mathematics.Vector3 Map(netDxf.Vector3 a)
        {
            return new OpenTK.Mathematics.Vector3((float)a.X, (float)a.Y, (float)a.Z);
        }
        private static OpenTK.Mathematics.Vector2 Map(netDxf.Vector2 a)
        {
            return new OpenTK.Mathematics.Vector2((float)a.X, (float)a.Y);
        }
        private static OpenTK.Mathematics.Vector3 Map3D(netDxf.Vector2 a)
        {
            return new OpenTK.Mathematics.Vector3((float)a.X, (float)a.Y, 0f);
        }
        private static OpenTK.Mathematics.Vector3 MapVec3(netDxf.AciColor a)
        {
            return new OpenTK.Mathematics.Vector3((float)a.R / 255f, (float)a.G / 255f, (float)a.B / 255f);
        }
        private static uint PackUnorm4x8(netDxf.AciColor a)
        {
            return Common.PackUnorm4x8(a.R, a.G, a.B, 1);
        }
        //private static LineType Map(netDxf.Tables.Linetype lineType)
        //{
        //    if (lineType.IsByLayer) return LineType.ByLayer;
        //    else if (lineType.IsByBlock) return LineType.ByBlock;
        //}
        private static float GetLineWidth(Lineweight w)
        {
            if (w > 0) return (float)w * 10f;
            return 1f;
        }

        public static bool Load(Scene scene, string file)
        {
            //load dxf
            try
            {
                var dxfVersion = DxfDocument.CheckDxfFileVersion(file);
                // netDxf is only compatible with AutoCad2000 and higher DXF versions
                Trace.WriteLine($"current dxf version {dxfVersion}");
                if (dxfVersion < netDxf.Header.DxfVersion.AutoCad2000)
                {
                    Debug.WriteLine($"only support AutoCad2000 and higher DXF versions, current version {dxfVersion}");
                    return false;
                }


                var doc = DxfDocument.Load(file);
                if (doc == null)
                {
                    Debug.WriteLine($"failed to load file {file}");
                    return false;
                }

                var n0 = doc.Entities.All.Count();
                var n1 = doc.Blocks.Count();
                var n2 = doc.Layers.Count();
                Trace.WriteLine($"entity count {n0} block {n1} layer {n2} ");

                foreach (var block in doc.Blocks)
                {
                    

                }
                //    Trace.WriteLine($"block entity count {block.Name} {block.Entities.Count} ");

                //counter
                int loadEntityCount = doc.Entities.Points.Count();
                loadEntityCount += doc.Entities.Lines.Count();
                loadEntityCount += doc.Entities.Circles.Count();
                loadEntityCount += doc.Entities.Ellipses.Count();
                loadEntityCount += doc.Entities.Arcs.Count();
                loadEntityCount += doc.Entities.Polylines2D.Count();
                loadEntityCount += doc.Entities.Polylines3D.Count();
                loadEntityCount += doc.Entities.PolyfaceMeshes.Count();
                loadEntityCount += doc.Entities.Faces3D.Count();
                loadEntityCount += doc.Entities.Solids.Count();
                loadEntityCount += doc.Entities.Meshes.Count();
                loadEntityCount += doc.Entities.Inserts.Count();

                Trace.WriteLine($"Loaded entity count: {loadEntityCount}");

                foreach (var e in doc.Layers)
                {
                    Trace.WriteLine($"layer name {e.Name}, linetypename {e.Linetype.Name}");
                    var layer = new Layer(e.Name);
                    scene.Layers.Add(layer);
                }

                foreach (var e in doc.Entities.All)
                    if (!AddEntity(scene, e))
                    {
                        Debug.WriteLine($"failed to load entity: {e.Type.ToString()} {e.CodeName}");
                    }

                //
                scene.UpdateAABB();
            }
            catch (Exception e)
            {
                Debug.WriteLine($"Processing failed: {e.Message}");
            }

            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.EntityObject entity)
        {
            if (entity == null) return false;
            switch (entity.Type)
            {
                case netDxf.Entities.EntityType.Arc:
                    return AddEntity(scene, (netDxf.Entities.Arc)entity);
                case netDxf.Entities.EntityType.Circle:
                    return AddEntity(scene, (netDxf.Entities.Circle)entity);
                case netDxf.Entities.EntityType.Dimension:
                    return AddEntity(scene, (netDxf.Entities.Dimension)entity);
                case netDxf.Entities.EntityType.Ellipse:
                    return AddEntity(scene, (netDxf.Entities.Ellipse)entity);
                case netDxf.Entities.EntityType.Face3D:
                    return AddEntity(scene, (netDxf.Entities.Face3D)entity);
                case netDxf.Entities.EntityType.Hatch:
                    return AddEntity(scene, (netDxf.Entities.Hatch)entity);
                case netDxf.Entities.EntityType.Image:
                    return AddEntity(scene, (netDxf.Entities.Image)entity);
                case netDxf.Entities.EntityType.Insert:
                    return AddEntity(scene, (netDxf.Entities.Insert)entity);
                case netDxf.Entities.EntityType.Leader:
                    return AddEntity(scene, (netDxf.Entities.Leader)entity);
                case netDxf.Entities.EntityType.Line:
                    return AddEntity(scene, (netDxf.Entities.Line)entity);
                case netDxf.Entities.EntityType.Mesh:
                    return AddEntity(scene, (netDxf.Entities.Mesh)entity);
                case netDxf.Entities.EntityType.MLine:
                    return AddEntity(scene, (netDxf.Entities.MLine)entity);
                case netDxf.Entities.EntityType.MText:
                    return AddEntity(scene, (netDxf.Entities.MText)entity);
                case netDxf.Entities.EntityType.Point:
                    return AddEntity(scene, (netDxf.Entities.Point)entity);
                case netDxf.Entities.EntityType.PolyfaceMesh:
                    return AddEntity(scene, (netDxf.Entities.PolyfaceMesh)entity);
                case netDxf.Entities.EntityType.PolygonMesh:
                    return AddEntity(scene, (netDxf.Entities.PolygonMesh)entity);
                case netDxf.Entities.EntityType.Polyline2D:
                    return AddEntity(scene, (netDxf.Entities.Polyline2D)entity);
                case netDxf.Entities.EntityType.Polyline3D:
                    return AddEntity(scene, (netDxf.Entities.Polyline3D)entity);
                case netDxf.Entities.EntityType.Ray:
                    return AddEntity(scene, (netDxf.Entities.Ray)entity);
                case netDxf.Entities.EntityType.Shape:
                    return AddEntity(scene, (netDxf.Entities.Shape)entity);
                case netDxf.Entities.EntityType.Solid:
                    return AddEntity(scene, (netDxf.Entities.Solid)entity);
                case netDxf.Entities.EntityType.Spline:
                    return AddEntity(scene, (netDxf.Entities.Spline)entity);
                case netDxf.Entities.EntityType.Text:
                    return AddEntity(scene, (netDxf.Entities.Text)entity);
                case netDxf.Entities.EntityType.Tolerance:
                    return AddEntity(scene, (netDxf.Entities.Tolerance)entity);
                case netDxf.Entities.EntityType.Trace:
                    return AddEntity(scene, (netDxf.Entities.Trace)entity);
                case netDxf.Entities.EntityType.Underlay:
                    return AddEntity(scene, (netDxf.Entities.Underlay)entity);
                case netDxf.Entities.EntityType.Viewport:
                    return AddEntity(scene, (netDxf.Entities.Viewport)entity);
                case netDxf.Entities.EntityType.Wipeout:
                    return AddEntity(scene, (netDxf.Entities.Wipeout)entity);
                case netDxf.Entities.EntityType.XLine:
                    return AddEntity(scene, (netDxf.Entities.XLine)entity);
                default:
                    Trace.TraceWarning($"unknown entity type {entity.Type.ToString()}");
                    return false;
            }
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.Point point)
        {
            var layer = scene.GetLayer(point.Layer.Name);

            var mesh = new Mesh(layer);
            layer.Meshes.Add(mesh);

            mesh.vertexOffset = scene.Vertices.Count;
            mesh.vertexCount = 1;
            mesh.primitiveType = PrimitiveType.Points;
            mesh.firstInstance = (uint)scene.InstanceAttributes.Count;

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = PackUnorm4x8(point.Color);
            instanceAttribute.LineWidth = GetLineWidth(point.Lineweight);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            var p = new Vertex(Map(point.Position));
            scene.Vertices.Add(p);
            return true;
        }

        private static bool AddEntity(Scene scene, netDxf.Entities.Line line)
        {
            var layer = scene.GetLayer(line.Layer.Name);

            var mesh = new Mesh(layer);
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.vertexCount = 2;
            mesh.primitiveType = PrimitiveType.LineStrip;
            mesh.firstInstance = (uint)scene.InstanceAttributes.Count;
            layer.Meshes.Add(mesh);

            scene.Vertices.Add(new Vertex(Map(line.StartPoint)));
            scene.Vertices.Add(new Vertex(Map(line.EndPoint)));
            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = PackUnorm4x8(line.Color);
            instanceAttribute.LineWidth = GetLineWidth(line.Lineweight);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.Ellipse ellipse)
        {
            var polyline = ellipse.ToPolyline2D(PRECISION);
            AddEntity(scene, polyline);
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.Circle circle)
        {
            var polyline = circle.ToPolyline2D(PRECISION);
            AddEntity(scene, polyline);
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.Arc arc)
        {
            var polyline = arc.ToPolyline2D(PRECISION);
            AddEntity(scene, polyline);
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.Polyline2D polyline)
        {
            var vertices = polyline.PolygonalVertexes(PRECISION);

            var layer = scene.GetLayer(polyline.Layer.Name);
            var mesh = new Mesh(layer);
            layer.Meshes.Add(mesh);

            mesh.vertexOffset = scene.Vertices.Count;
            mesh.vertexCount = (uint)vertices.Count;
            mesh.primitiveType = PrimitiveType.LineStrip;
            mesh.firstInstance = (uint)scene.InstanceAttributes.Count;

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = PackUnorm4x8(polyline.Color);
            instanceAttribute.LineWidth = GetLineWidth(polyline.Lineweight);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            foreach (var v in vertices)
                scene.Vertices.Add(new Vertex(((float)v.X, (float)v.Y, 0f)));

            if (polyline.IsClosed)
            {
                mesh.vertexCount += 1;
                var v = vertices[0];
                scene.Vertices.Add(new Vertex(((float)v.X, (float)v.Y, 0f)));
            }
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.Polyline3D polyline)
        {
            var vertices = polyline.PolygonalVertexes(PRECISION);

            var layer = scene.GetLayer(polyline.Layer.Name);
            var mesh = new Mesh(layer);
            layer.Meshes.Add(mesh);

            mesh.vertexOffset = scene.Vertices.Count;
            mesh.vertexCount = (uint)vertices.Count;
            mesh.primitiveType = PrimitiveType.LineStrip;
            mesh.firstInstance = (uint)scene.InstanceAttributes.Count;

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = PackUnorm4x8(polyline.Color);
            instanceAttribute.LineWidth = GetLineWidth(polyline.Lineweight);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            foreach (var v in vertices)
                scene.Vertices.Add(new Vertex(Map(v)));

            if (polyline.IsClosed)
            {
                mesh.vertexCount += 1;
                var v = vertices[0];
                scene.Vertices.Add(new Vertex(Map(vertices[0])));
            }
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.PolyfaceMesh polyFaceMesh)
        {
            var layer = scene.GetLayer(polyFaceMesh.Layer.Name);

            //
            foreach (var face in polyFaceMesh.Faces)
            {
                var mesh = new Mesh(layer);
                layer.Meshes.Add(mesh);

                mesh.vertexOffset = scene.Vertices.Count;
                mesh.primitiveType = PrimitiveType.LineStrip;
                mesh.firstInstance = (uint)scene.InstanceAttributes.Count;
                mesh.firstIndex = (UInt32)scene.Indices.Count;
                mesh.indexCount = (UInt32)face.VertexIndexes.Length;

                var instanceAttribute = new InstanceAttribute();
                instanceAttribute.Color = PackUnorm4x8(polyFaceMesh.Color);
                instanceAttribute.LineWidth = GetLineWidth(polyFaceMesh.Lineweight);
                instanceAttribute.primitiveType = (int)mesh.primitiveType;
                scene.InstanceAttributes.Add(instanceAttribute);

                int minusIndex = -1;
                for (int i = 0; i < face.VertexIndexes.Length; ++i)
                {
                    if (face.VertexIndexes[i] < 0)
                        minusIndex = i;
                }
                List<short> indices = [];
                if (minusIndex >= 0)
                {
                    var arr = face.VertexIndexes.Skip(minusIndex + 1);
                    indices.AddRange(arr);
                    indices.AddRange(face.VertexIndexes.Take(minusIndex + 1));
                }

                foreach (var i in indices)
                    scene.Indices.Add((ushort)(Math.Abs(i) - 1));
            }
            foreach (var v in polyFaceMesh.Vertexes)
                scene.Vertices.Add(new Vertex(Map(v)));
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.Face3D face3D)
        {
            //Trace.WriteLine($"face3d {face3D.Linetype}");
            //var vertices = face3D.PolygonalVertexes(PRECISION);

            var layer = scene.GetLayer(face3D.Layer.Name);
            var mesh = new Mesh(layer);
            layer.Meshes.Add(mesh);

            mesh.vertexOffset = scene.Vertices.Count;
            mesh.vertexCount = 6;
            mesh.primitiveType = PrimitiveType.Triangles;
            mesh.firstInstance = (uint)scene.InstanceAttributes.Count;

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = PackUnorm4x8(face3D.Color);
            instanceAttribute.LineWidth = GetLineWidth(face3D.Lineweight);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            var n = Vector3.CrossProduct(face3D.SecondVertex - face3D.FirstVertex, face3D.ThirdVertex - face3D.SecondVertex);
            n.Normalize();

            scene.Vertices.Add(new Vertex(Map(face3D.FirstVertex), Map(n)));
            scene.Vertices.Add(new Vertex(Map(face3D.SecondVertex), Map(n)));
            scene.Vertices.Add(new Vertex(Map(face3D.ThirdVertex), Map(n)));

            scene.Vertices.Add(new Vertex(Map(face3D.FirstVertex), Map(n)));
            scene.Vertices.Add(new Vertex(Map(face3D.ThirdVertex), Map(n)));
            scene.Vertices.Add(new Vertex(Map(face3D.FourthVertex), Map(n)));
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.Solid solid)
        {
            //Trace.WriteLine($"load solid {solid.CodeName}");

            var layer = scene.GetLayer(solid.Layer.Name);
            var mesh = new Mesh(layer);
            layer.Meshes.Add(mesh);

            mesh.vertexOffset = scene.Vertices.Count;
            mesh.vertexCount = 6;
            mesh.primitiveType = PrimitiveType.Triangles;
            mesh.firstInstance = (uint)scene.InstanceAttributes.Count;

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = PackUnorm4x8(solid.Color);
            instanceAttribute.LineWidth = GetLineWidth(solid.Lineweight);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            var n = Vector2.CrossProduct(solid.SecondVertex - solid.FirstVertex, solid.ThirdVertex - solid.SecondVertex);

            scene.Vertices.Add(new Vertex(Map3D(solid.FirstVertex), new OpenTK.Mathematics.Vector3(0, 0, Math.Sign(n))));
            scene.Vertices.Add(new Vertex(Map3D(solid.SecondVertex), new OpenTK.Mathematics.Vector3(0, 0, Math.Sign(n))));
            scene.Vertices.Add(new Vertex(Map3D(solid.ThirdVertex), new OpenTK.Mathematics.Vector3(0, 0, Math.Sign(n))));

            scene.Vertices.Add(new Vertex(Map3D(solid.SecondVertex), new OpenTK.Mathematics.Vector3(0, 0, Math.Sign(n))));
            scene.Vertices.Add(new Vertex(Map3D(solid.ThirdVertex), new OpenTK.Mathematics.Vector3(0, 0, Math.Sign(n))));
            scene.Vertices.Add(new Vertex(Map3D(solid.FourthVertex), new OpenTK.Mathematics.Vector3(0, 0, Math.Sign(n))));
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.Mesh dxfmesh)
        {
            var layer = scene.GetLayer(dxfmesh.Layer.Name);
            var mesh = new Mesh(layer);
            layer.Meshes.Add(mesh);

            mesh.vertexOffset = scene.Vertices.Count;
            //mesh.firstIndex = (uint)scene.Indices.Count;
            mesh.primitiveType = PrimitiveType.Triangles;
            mesh.firstInstance = (uint)scene.InstanceAttributes.Count;

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = PackUnorm4x8(dxfmesh.Color);
            instanceAttribute.LineWidth = GetLineWidth(dxfmesh.Lineweight);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            foreach (var face in dxfmesh.Faces)
            {
                var v0 = dxfmesh.Vertexes[face[0]];
                var v1 = dxfmesh.Vertexes[face[1]];
                var v2 = dxfmesh.Vertexes[face[2]];

                var n = Vector3.CrossProduct(v1 - v0, v2 - v1);
                n.Normalize();
                scene.Vertices.Add(new Vertex(Map(v0), Map(n)));
                scene.Vertices.Add(new Vertex(Map(v1), Map(n)));
                scene.Vertices.Add(new Vertex(Map(v2), Map(n)));

                if (face.Length == 4)
                {
                    var v3 = dxfmesh.Vertexes[face[3]];
                    n = Vector3.CrossProduct(v2 - v0, v3 - v2);
                    n.Normalize();

                    scene.Vertices.Add(new Vertex(Map(v0), Map(n)));
                    scene.Vertices.Add(new Vertex(Map(v2), Map(n)));
                    scene.Vertices.Add(new Vertex(Map(v3), Map(n)));
                }
            }
            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            return true;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Insert insert)
        {
            //Trace.WriteLine($"loading insert {insert.CodeName} {insert.Block.Name}");
            foreach (var entity in insert.Block.Entities)
                AddEntity(scene, entity);

            //
            foreach (var entity in insert.Explode())
                AddEntity(scene, entity);
            return true;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Trace trace)
        {
            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Shape shape)
        {

            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.PolygonMesh polygonMesh)
        {

            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Text text)
        {
            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.MText mtext)
        {

            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Hatch hatch)
        {

            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Image image)
        {

            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Leader leader)
        {

            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Tolerance tolerance)
        {
            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Underlay underlay)
        {
            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.MLine mline)
        {
            foreach (var entity in mline.Explode())
                AddEntity(scene, entity);
            return true;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Dimension dimension)
        {
            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Spline spline)
        {
            AddEntity(scene, spline.ToPolyline3D(PRECISION));
            return true;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Ray ray)
        {
            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Viewport viewport)
        {
            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.XLine xline)
        {
            return false;
        }
        public static bool AddEntity(Scene scene, netDxf.Entities.Wipeout wipeout)
        {
            return false;
        }
    }
}
