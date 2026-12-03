using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace CloverPitCoop
{
    /// <summary>
    /// The game's meshes are not CPU-readable, so their triangles can't be edited directly. These helpers read a
    /// mesh back from the GPU into a new, readable copy, so pieces of it can be removed or split off.
    /// </summary>
    internal static class MeshTools
    {
        /// <summary>A readable copy of <paramref name="src"/> (null if the GPU readback isn't possible).</summary>
        public static Mesh ReadableCopy(Mesh src)
        {
            if (src == null) return null;
            if (src.isReadable) { var m = UnityEngine.Object.Instantiate(src); m.name = src.name; return m; }
            try { return ReadBack(src); }
            catch (Exception e) { Plugin.Log.LogWarning($"MeshTools: could not read back mesh '{src.name}': {e.Message}"); return null; }
        }

        private static Mesh ReadBack(Mesh src)
        {
            int vc = src.vertexCount;
            var attrs = src.GetVertexAttributes();
            var streams = new Dictionary<int, byte[]>();
            var strides = new Dictionary<int, int>();
            foreach (var a in attrs)
            {
                if (streams.ContainsKey(a.stream)) continue;
                int stride = src.GetVertexBufferStride(a.stream);
                var bytes = new byte[vc * stride];
                using (GraphicsBuffer gb = src.GetVertexBuffer(a.stream))
                {
                    if (gb == null) throw new Exception("no vertex buffer " + a.stream);
                    gb.GetData(bytes);
                }
                streams[a.stream] = bytes;
                strides[a.stream] = stride;
            }

            var mesh = new Mesh { name = src.name + " (coop)", indexFormat = src.indexFormat };
            Vector4[] Read(VertexAttributeDescriptor a)
            {
                byte[] data = streams[a.stream];
                int stride = strides[a.stream];
                int off = src.GetVertexAttributeOffset(a.attribute);
                var res = new Vector4[vc];
                int size = FormatSize(a.format);
                for (int v = 0; v < vc; v++)
                {
                    int p = v * stride + off;
                    var r = new Vector4();
                    for (int d = 0; d < a.dimension && d < 4; d++) r[d] = Decode(data, p + d * size, a.format);
                    res[v] = r;
                }
                return res;
            }

            Vector4[] weights = null, indices = null; int weightDim = 0, indexDim = 0;
            foreach (var a in attrs)
            {
                Vector4[] d = Read(a);
                switch (a.attribute)
                {
                    case VertexAttribute.Position: mesh.SetVertices(Array.ConvertAll(d, x => (Vector3)x)); break;
                    case VertexAttribute.Normal: mesh.SetNormals(Array.ConvertAll(d, x => (Vector3)x)); break;
                    case VertexAttribute.Tangent: mesh.SetTangents(d); break;
                    case VertexAttribute.Color: mesh.SetColors(Array.ConvertAll(d, x => (Color)x)); break;
                    case VertexAttribute.BlendWeight: weights = d; weightDim = a.dimension; break;
                    case VertexAttribute.BlendIndices: indices = d; indexDim = a.dimension; break;
                    default:
                        if (a.attribute >= VertexAttribute.TexCoord0 && a.attribute <= VertexAttribute.TexCoord7)
                            mesh.SetUVs(a.attribute - VertexAttribute.TexCoord0, new List<Vector4>(d));
                        break;
                }
            }
            if (indices != null)
            {
                var bw = new BoneWeight[vc];
                for (int v = 0; v < vc; v++)
                {
                    var b = new BoneWeight();
                    float w0 = weights != null ? weights[v].x : 1f, w1 = weights != null && weightDim > 1 ? weights[v].y : 0f;
                    float w2 = weights != null && weightDim > 2 ? weights[v].z : 0f, w3 = weights != null && weightDim > 3 ? weights[v].w : 0f;
                    if (weights != null && weightDim < 4) { float sum = w0 + w1 + w2; if (weightDim == 1) w0 = 1f; else if (sum < 1f) { /* last weight is implied */ if (weightDim == 2) w1 = 1f - w0; if (weightDim == 3) w2 = 1f - w0 - w1; } }
                    b.boneIndex0 = (int)indices[v].x; b.weight0 = w0;
                    if (indexDim > 1) { b.boneIndex1 = (int)indices[v].y; b.weight1 = w1; }
                    if (indexDim > 2) { b.boneIndex2 = (int)indices[v].z; b.weight2 = w2; }
                    if (indexDim > 3) { b.boneIndex3 = (int)indices[v].w; b.weight3 = w3; }
                    bw[v] = b;
                }
                mesh.boneWeights = bw;
                try { mesh.bindposes = src.bindposes; } catch { }
            }

            // Indices.
            int isz = src.indexFormat == IndexFormat.UInt16 ? 2 : 4;
            int total = 0;
            for (int s = 0; s < src.subMeshCount; s++) { var d = src.GetSubMesh(s); total = Math.Max(total, d.indexStart + d.indexCount); }
            var ib = new byte[total * isz];
            using (GraphicsBuffer gb = src.GetIndexBuffer())
            {
                if (gb == null) throw new Exception("no index buffer");
                gb.GetData(ib);
            }
            mesh.subMeshCount = src.subMeshCount;
            for (int s = 0; s < src.subMeshCount; s++)
            {
                var d = src.GetSubMesh(s);
                var list = new int[d.indexCount];
                for (int i = 0; i < d.indexCount; i++)
                {
                    int p = (d.indexStart + i) * isz;
                    list[i] = (isz == 2 ? BitConverter.ToUInt16(ib, p) : (int)BitConverter.ToUInt32(ib, p)) + d.baseVertex;
                }
                mesh.SetIndices(list, d.topology, s, false);
            }
            mesh.RecalculateBounds();
            return mesh;
        }

        private static int FormatSize(VertexAttributeFormat f)
        {
            switch (f)
            {
                case VertexAttributeFormat.Float32: case VertexAttributeFormat.UInt32: case VertexAttributeFormat.SInt32: return 4;
                case VertexAttributeFormat.Float16: case VertexAttributeFormat.UNorm16: case VertexAttributeFormat.SNorm16:
                case VertexAttributeFormat.UInt16: case VertexAttributeFormat.SInt16: return 2;
                default: return 1;
            }
        }

        private static float Decode(byte[] b, int p, VertexAttributeFormat f)
        {
            switch (f)
            {
                case VertexAttributeFormat.Float32: return BitConverter.ToSingle(b, p);
                case VertexAttributeFormat.Float16: return HalfToFloat(BitConverter.ToUInt16(b, p));
                case VertexAttributeFormat.UNorm8: return b[p] / 255f;
                case VertexAttributeFormat.SNorm8: return Mathf.Max((sbyte)b[p] / 127f, -1f);
                case VertexAttributeFormat.UInt8: return b[p];
                case VertexAttributeFormat.SInt8: return (sbyte)b[p];
                case VertexAttributeFormat.UNorm16: return BitConverter.ToUInt16(b, p) / 65535f;
                case VertexAttributeFormat.SNorm16: return Mathf.Max(BitConverter.ToInt16(b, p) / 32767f, -1f);
                case VertexAttributeFormat.UInt16: return BitConverter.ToUInt16(b, p);
                case VertexAttributeFormat.SInt16: return BitConverter.ToInt16(b, p);
                case VertexAttributeFormat.UInt32: return BitConverter.ToUInt32(b, p);
                case VertexAttributeFormat.SInt32: return BitConverter.ToInt32(b, p);
                default: return 0f;
            }
        }

        private static float HalfToFloat(ushort h)
        {
            int sign = (h >> 15) & 1, exp = (h >> 10) & 0x1f, mant = h & 0x3ff;
            float v;
            if (exp == 0) v = mant / 1024f * Mathf.Pow(2f, -14f);
            else if (exp == 31) v = mant == 0 ? float.PositiveInfinity : float.NaN;
            else v = (1f + mant / 1024f) * Mathf.Pow(2f, exp - 15);
            return sign == 1 ? -v : v;
        }

        /// <summary>
        /// Splits a mesh into connected pieces (vertices at the same spot count as joined) and returns, per triangle,
        /// the id of its piece. Only triangle-list submeshes are considered.
        /// </summary>
        public static List<int>[] Pieces(Mesh m, out int[] vertexPiece)
        {
            Vector3[] v = m.vertices;
            var parent = new int[v.Length];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
            void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[a] = b; }
            var tris = new List<int>[m.subMeshCount];
            for (int s = 0; s < m.subMeshCount; s++)
            {
                tris[s] = new List<int>(m.GetTriangles(s));
                for (int t = 0; t + 2 < tris[s].Count; t += 3) { Union(tris[s][t], tris[s][t + 1]); Union(tris[s][t + 2], tris[s][t + 1]); }
            }
            var seen = new Dictionary<Vector3Int, int>();
            for (int i = 0; i < v.Length; i++)
            {
                var key = new Vector3Int(Mathf.RoundToInt(v[i].x * 1000f), Mathf.RoundToInt(v[i].y * 1000f), Mathf.RoundToInt(v[i].z * 1000f));
                if (seen.TryGetValue(key, out int j)) Union(i, j); else seen[key] = i;
            }
            vertexPiece = new int[v.Length];
            for (int i = 0; i < v.Length; i++) vertexPiece[i] = Find(i);
            return tris;
        }
    }
}
