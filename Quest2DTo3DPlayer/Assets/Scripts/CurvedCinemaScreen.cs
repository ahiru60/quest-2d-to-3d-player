using UnityEngine;

namespace Quest2DTo3D
{
    /// <summary>
    /// Generates a comfortable curved VR cinema screen mesh (default 16:9 aspect ratio)
    /// centered around the viewer.
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class CurvedCinemaScreen : MonoBehaviour
    {
        [SerializeField, Range(2f, 15f)] private float radius = 4.5f;
        [SerializeField, Range(20f, 120f)] private float horizontalArcDegrees = 68f;
        [SerializeField] private float aspectRatio = 16f / 9f;
        [SerializeField, Range(8, 64)] private int horizontalSegments = 32;
        [SerializeField, Range(2, 16)] private int verticalSegments = 8;

        private void Awake()
        {
            RebuildMesh();
        }

        public void RebuildMesh()
        {
            var mesh = new Mesh { name = "CurvedCinemaScreenMesh" };

            float arcRad = horizontalArcDegrees * Mathf.Deg2Rad;
            float arcLength = radius * arcRad;
            float height = arcLength / Mathf.Max(0.1f, aspectRatio);

            int cols = horizontalSegments + 1;
            int rows = verticalSegments + 1;
            var vertices = new Vector3[cols * rows];
            var uvs = new Vector2[cols * rows];
            var triangles = new int[horizontalSegments * verticalSegments * 6];

            for (int y = 0; y < rows; y++)
            {
                float v = (float)y / verticalSegments;
                float py = (v - 0.5f) * height;

                for (int x = 0; x < cols; x++)
                {
                    float u = (float)x / horizontalSegments;
                    float angle = (u - 0.5f) * arcRad;

                    // Curve wraps gently toward the viewer (placed at local origin looking along +Z)
                    float px = Mathf.Sin(angle) * radius;
                    float pz = Mathf.Cos(angle) * radius;

                    int idx = y * cols + x;
                    vertices[idx] = new Vector3(px, py, pz);
                    uvs[idx] = new Vector2(u, v);
                }
            }

            int tri = 0;
            for (int y = 0; y < verticalSegments; y++)
            {
                for (int x = 0; x < horizontalSegments; x++)
                {
                    int bl = y * cols + x;
                    int br = bl + 1;
                    int tl = bl + cols;
                    int tr = tl + 1;

                    // Front face points inward toward viewer (-Z)
                    triangles[tri++] = bl;
                    triangles[tri++] = tl;
                    triangles[tri++] = br;

                    triangles[tri++] = br;
                    triangles[tri++] = tl;
                    triangles[tri++] = tr;
                }
            }

            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            GetComponent<MeshFilter>().sharedMesh = mesh;
        }
    }
}
