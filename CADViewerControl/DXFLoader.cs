using System.Diagnostics;
using System.IO;
using OpenTK.Graphics.OpenGL;
using netDxf;
using System.Windows.Media.Animation;
using netDxf.GTE;
using System.Net.NetworkInformation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Drawing.Drawing2D;

namespace OpenTK.Wpf
{
    internal class DXFLoader
    {
        private const int PRECISION = 32;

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

        private static uint GetColor(netDxf.AciColor a, netDxf.Tables.Layer layer)
        {
            var col = a.ToColor();
            if (a.IsByLayer && layer != null)
                col = System.Drawing.Color.FromArgb(layer.Color.R, layer.Color.G, layer.Color.B);
            return Common.PackUnorm4x8(col.R, col.G, col.B, 255);
        }
        private static OpenTK.Mathematics.Vector2 Map(Vector2 p, float rotation)
        {
            return Map(netDxf.MathHelper.Transform(p, rotation, CoordinateSystem.World, CoordinateSystem.Object));
        }
        private static OpenTK.Mathematics.Vector3 Map(Vector3 p, Vector3 n)
        {
            return Map(netDxf.MathHelper.Transform(p, n, CoordinateSystem.World, CoordinateSystem.Object));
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

        internal static DxfLoadOutcome Load(string file)
        {
            var scene = new Scene();
            var issues = new List<DxfLoadIssue>();
            var loadedEntityCount = 0;
            var skippedEntityCount = 0;

            try
            {
                if (!string.Equals(Path.GetExtension(file), ".dxf", StringComparison.OrdinalIgnoreCase))
                    return Failed(scene, "Only DXF files can be loaded.");

                var dxfVersion = DxfDocument.CheckDxfFileVersion(file);
                Trace.WriteLine($"current dxf version {dxfVersion}");
                if (dxfVersion < netDxf.Header.DxfVersion.AutoCad2000)
                    return Failed(scene, $"DXF version {dxfVersion} is older than AutoCAD 2000.");

                var doc = DxfDocument.Load(file);
                if (doc == null)
                    return Failed(scene, $"Failed to load DXF file '{file}'.");

                var n0 = doc.Entities.All.Count();
                var n1 = doc.Blocks.Count();
                var n2 = doc.Layers.Count();
                Trace.WriteLine($"entity count {n0} block {n1} layer {n2} ");

                foreach (var e in doc.Layers)
                {
                    Trace.WriteLine($"layer name {e.Name}, linetypename {e.Linetype.Name}");
                    var layer = new Layer(e.Name);
                    scene.Layers.Add(layer);
                }

                foreach (var e in doc.Entities.All)
                {
                    if (AddEntity(scene, e, e, issues))
                        loadedEntityCount++;
                    else
                    {
                        skippedEntityCount++;
                    }
                }

                scene.UpdateAABB();

                var status = issues.Count == 0 ? DxfLoadStatus.Success : DxfLoadStatus.PartialSuccess;
                var result = new DxfLoadResult(status, loadedEntityCount, skippedEntityCount, issues);
                return new DxfLoadOutcome(scene, result);
            }
            catch (Exception e)
            {
                Trace.WriteLine($"DXF load failed: {e.Message}");
                return Failed(scene, e.Message, loadedEntityCount, skippedEntityCount, issues);
            }
        }

        private static DxfLoadOutcome Failed(
            Scene scene,
            string message,
            int loadedEntityCount = 0,
            int skippedEntityCount = 0,
            IEnumerable<DxfLoadIssue>? issues = null)
        {
            scene.Dispose();
            return new DxfLoadOutcome(
                null,
                new DxfLoadResult(DxfLoadStatus.Failed, loadedEntityCount, skippedEntityCount, issues, message));
        }

        private static bool AddEntity(
            Scene scene,
            netDxf.Entities.EntityObject entity,
            netDxf.Entities.EntityObject sourceEntity,
            List<DxfLoadIssue> issues)
        {
            if (entity == null) return false;

            var vertexCount = scene.Vertices.Count;
            var indexCount = scene.Indices.Count;
            var instanceCount = scene.InstanceAttributes.Count;
            var layers = scene.Layers.ToArray();
            var meshCounts = layers.Select(layer => layer.Meshes.Count).ToArray();
            var issueCount = issues.Count;

            try
            {
                var loaded = AddEntityCore(scene, entity, sourceEntity, issues);
                if (!loaded)
                {
                    RollbackEntity(scene, vertexCount, indexCount, instanceCount, layers, meshCounts);
                    if (issues.Count == issueCount)
                        issues.Add(CreateIssue(sourceEntity, entity, DxfLoadIssueKind.UnsupportedEntity, "Entity type is not supported."));
                }
                return loaded;
            }
            catch (Exception e)
            {
                RollbackEntity(scene, vertexCount, indexCount, instanceCount, layers, meshCounts);
                if (issues.Count > issueCount)
                    issues.RemoveRange(issueCount, issues.Count - issueCount);
                issues.Add(CreateIssue(sourceEntity, entity, DxfLoadIssueKind.ConversionFailed, e.Message));
                return false;
            }
        }

        private static void RollbackEntity(
            Scene scene,
            int vertexCount,
            int indexCount,
            int instanceCount,
            Layer[] layers,
            int[] meshCounts)
        {
            scene.Vertices.RemoveRange(vertexCount, scene.Vertices.Count - vertexCount);
            scene.Indices.RemoveRange(indexCount, scene.Indices.Count - indexCount);
            scene.InstanceAttributes.RemoveRange(instanceCount, scene.InstanceAttributes.Count - instanceCount);

            for (var i = scene.Layers.Count - 1; i >= layers.Length; i--)
            {
                scene.Layers[i].Dispose();
                scene.Layers.RemoveAt(i);
            }

            for (var i = 0; i < layers.Length; i++)
            {
                var meshList = layers[i].Meshes;
                if (meshList.Count > meshCounts[i])
                    meshList.RemoveRange(meshCounts[i], meshList.Count - meshCounts[i]);
            }
        }

        private static DxfLoadIssue CreateIssue(
            netDxf.Entities.EntityObject sourceEntity,
            netDxf.Entities.EntityObject entity,
            DxfLoadIssueKind kind,
            string message)
        {
            var handle = string.IsNullOrWhiteSpace(sourceEntity.Handle) ? null : sourceEntity.Handle;
            return new DxfLoadIssue(sourceEntity.CodeName, handle, kind, message);
        }

        private static bool AddEntityCore(
            Scene scene,
            netDxf.Entities.EntityObject entity,
            netDxf.Entities.EntityObject sourceEntity,
            List<DxfLoadIssue> issues)
        {
            switch (entity.Type)
            {
                case netDxf.Entities.EntityType.Arc: return AddEntity(scene, (netDxf.Entities.Arc)entity);
                case netDxf.Entities.EntityType.Circle: return AddEntity(scene, (netDxf.Entities.Circle)entity);
                case netDxf.Entities.EntityType.Dimension: return AddEntity(scene, (netDxf.Entities.Dimension)entity);
                case netDxf.Entities.EntityType.Ellipse: return AddEntity(scene, (netDxf.Entities.Ellipse)entity);
                case netDxf.Entities.EntityType.Face3D: return AddEntity(scene, (netDxf.Entities.Face3D)entity);
                case netDxf.Entities.EntityType.Hatch: return AddEntity(scene, (netDxf.Entities.Hatch)entity);
                case netDxf.Entities.EntityType.Image: return AddEntity(scene, (netDxf.Entities.Image)entity);
                case netDxf.Entities.EntityType.Insert: return AddEntity(scene, (netDxf.Entities.Insert)entity, sourceEntity, issues);
                case netDxf.Entities.EntityType.Leader: return AddEntity(scene, (netDxf.Entities.Leader)entity);
                case netDxf.Entities.EntityType.Line: return AddEntity(scene, (netDxf.Entities.Line)entity);
                case netDxf.Entities.EntityType.Mesh: return AddEntity(scene, (netDxf.Entities.Mesh)entity);
                case netDxf.Entities.EntityType.MLine: return AddEntity(scene, (netDxf.Entities.MLine)entity, sourceEntity, issues);
                case netDxf.Entities.EntityType.MText: return AddEntity(scene, (netDxf.Entities.MText)entity);
                case netDxf.Entities.EntityType.Point: return AddEntity(scene, (netDxf.Entities.Point)entity);
                case netDxf.Entities.EntityType.PolyfaceMesh: return AddEntity(scene, (netDxf.Entities.PolyfaceMesh)entity);
                case netDxf.Entities.EntityType.PolygonMesh: return AddEntity(scene, (netDxf.Entities.PolygonMesh)entity);
                case netDxf.Entities.EntityType.Polyline2D: return AddEntity(scene, (netDxf.Entities.Polyline2D)entity);
                case netDxf.Entities.EntityType.Polyline3D: return AddEntity(scene, (netDxf.Entities.Polyline3D)entity);
                case netDxf.Entities.EntityType.Ray: return AddEntity(scene, (netDxf.Entities.Ray)entity);
                case netDxf.Entities.EntityType.Shape: return AddEntity(scene, (netDxf.Entities.Shape)entity);
                case netDxf.Entities.EntityType.Solid: return AddEntity(scene, (netDxf.Entities.Solid)entity);
                case netDxf.Entities.EntityType.Spline: return AddEntity(scene, (netDxf.Entities.Spline)entity);
                case netDxf.Entities.EntityType.Text: return AddEntity(scene, (netDxf.Entities.Text)entity);
                case netDxf.Entities.EntityType.Tolerance: return AddEntity(scene, (netDxf.Entities.Tolerance)entity);
                case netDxf.Entities.EntityType.Trace: return AddEntity(scene, (netDxf.Entities.Trace)entity);
                case netDxf.Entities.EntityType.Underlay: return AddEntity(scene, (netDxf.Entities.Underlay)entity);
                case netDxf.Entities.EntityType.Viewport: return AddEntity(scene, (netDxf.Entities.Viewport)entity);
                case netDxf.Entities.EntityType.Wipeout: return AddEntity(scene, (netDxf.Entities.Wipeout)entity);
                case netDxf.Entities.EntityType.XLine: return AddEntity(scene, (netDxf.Entities.XLine)entity);
                default: return false;
            }
        }

        //var 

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
            instanceAttribute.Color = GetColor(point.Color, point.Layer);
            instanceAttribute.LineWidth = GetLineWidth(point.Lineweight);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            scene.Vertices.Add(new Vertex(Map(point.Position)));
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
            instanceAttribute.Color = GetColor(line.Color, line.Layer);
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
            instanceAttribute.Color = GetColor(polyline.Color, polyline.Layer);
            instanceAttribute.LineWidth = GetLineWidth(polyline.Lineweight);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            foreach (var v in vertices)
            {
                scene.Vertices.Add(new Vertex(Map(netDxf.MathHelper.Transform(v, polyline.Normal, polyline.Elevation))));
            }

            if (polyline.IsClosed)
            {
                mesh.vertexCount += 1;
                var v = vertices[0];
                scene.Vertices.Add(new Vertex(Map(netDxf.MathHelper.Transform(v, polyline.Normal, polyline.Elevation))));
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
            instanceAttribute.Color = GetColor(polyline.Color, polyline.Layer);
            instanceAttribute.LineWidth = GetLineWidth(polyline.Lineweight);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            foreach (var v in vertices)
                scene.Vertices.Add(new Vertex(Map(v)));
            //scene.Vertices.Add(new Vertex(Map(netDxf.MathHelper.Transform(v, polyline.Normal, CoordinateSystem.Object, CoordinateSystem.World))));

            if (polyline.IsClosed)
            {
                mesh.vertexCount += 1;
                var v = vertices[0];
                scene.Vertices.Add(new Vertex(Map(vertices[0])));
                //scene.Vertices.Add(new Vertex(Map(netDxf.MathHelper.Transform(v, polyline.Normal, CoordinateSystem.Object, CoordinateSystem.World))));
            }
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.PolyfaceMesh polyFaceMesh)
        {
            var layer = scene.GetLayer(polyFaceMesh.Layer.Name);
            if (layer == null)
                return false;

            var vertexOffset = scene.Vertices.Count;
            foreach (var vertex in polyFaceMesh.Vertexes)
                scene.Vertices.Add(new Vertex(Map(vertex)));

            foreach (var face in polyFaceMesh.Faces)
            {
                var faceIndexes = face.VertexIndexes;
                for (var i = 0; i < faceIndexes.Length; i++)
                {
                    var current = faceIndexes[i];
                    var next = faceIndexes[(i + 1) % faceIndexes.Length];
                    if (current <= 0) continue;

                    var currentIndex = Math.Abs((int)current) - 1;
                    var nextIndex = Math.Abs((int)next) - 1;
                    if (currentIndex >= polyFaceMesh.Vertexes.Count() || nextIndex >= polyFaceMesh.Vertexes.Count())
                        throw new InvalidDataException("Polyface mesh contains a vertex index outside its vertex list.");

                    var mesh = new Mesh(layer)
                    {
                        vertexOffset = vertexOffset,
                        primitiveType = PrimitiveType.Lines,
                        firstInstance = (uint)scene.InstanceAttributes.Count,
                        firstIndex = (uint)scene.Indices.Count,
                        indexCount = 2
                    };
                    layer.Meshes.Add(mesh);

                    var instanceAttribute = new InstanceAttribute
                    {
                        Color = GetColor(polyFaceMesh.Color, polyFaceMesh.Layer),
                        LineWidth = GetLineWidth(polyFaceMesh.Lineweight),
                        primitiveType = (int)mesh.primitiveType
                    };
                    scene.InstanceAttributes.Add(instanceAttribute);
                    scene.Indices.Add((ushort)currentIndex);
                    scene.Indices.Add((ushort)nextIndex);
                }
            }
            return true;
        }
        private static bool AddEntity(Scene scene, netDxf.Entities.Face3D face3D)
        {
            var layer = scene.GetLayer(face3D.Layer.Name);
            var mesh = new Mesh(layer);
            layer.Meshes.Add(mesh);

            mesh.vertexOffset = scene.Vertices.Count;
            mesh.vertexCount = 6;
            mesh.primitiveType = PrimitiveType.Triangles;
            mesh.firstInstance = (uint)scene.InstanceAttributes.Count;

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = GetColor(face3D.Color, face3D.Layer);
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
            instanceAttribute.Color = GetColor(solid.Color, solid.Layer);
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
            instanceAttribute.Color = GetColor(dxfmesh.Color, dxfmesh.Layer);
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
        private static bool AddEntity(
            Scene scene,
            netDxf.Entities.Insert insert,
            netDxf.Entities.EntityObject sourceEntity,
            List<DxfLoadIssue> issues)
        {
            var loaded = false;
            foreach (var entity in insert.Explode())
                loaded |= AddEntity(scene, entity, sourceEntity, issues);
            return loaded;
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
        private static bool AddEntity(Scene scene, netDxf.Entities.Text text)
        {
            //var a = text.Style.FontFile;
            var font = text.Style.FontFile;
            switch (font)
            {
                case "simplex.shx":
                case "txt.shx":
                case "romans.shx":
                    font = "Arial";  // 或者 "SimSun" 用于中文
                    break;
                default:
                    font = text.Style.FontFamilyName;
                    break;
            }
            if (font == null)
                font = "Arial";


            //Trace.WriteLine($"====== {text.Linetype.ToString()} {text.Style.ToString()} {text.Style.FontFile} {text.Style.FontFamilyName} {text.Value}");

            var textPath = FontLoader.GetFontPath(text.Value, font, (float)text.Height);

            List<OpenTK.Mathematics.Vector3> positions=[];
            for (int i = 0; i < textPath.Count(); i += 2)
            {
                Vector3 p = new Vector3(textPath[i], textPath[i + 1], 0);

                var rotM = Matrix3.RotationZ(text.Rotation);
                p = rotM * p;
                p += text.Position;
                positions.Add(Map(p));
            }
            var arr = positions.ToArray();

            var layer = scene.GetLayer(text.Layer.Name);
            if (layer == null)
                return false;
            Scene.BuildTriangles(scene, layer, arr, GetColor(text.Color, text.Layer));

            return true;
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
        private static bool AddEntity(
            Scene scene,
            netDxf.Entities.MLine mline,
            netDxf.Entities.EntityObject sourceEntity,
            List<DxfLoadIssue> issues)
        {
            var loaded = false;
            foreach (var entity in mline.Explode())
                loaded |= AddEntity(scene, entity, sourceEntity, issues);
            return loaded;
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
