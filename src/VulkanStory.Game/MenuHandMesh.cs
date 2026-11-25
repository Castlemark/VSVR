using System.Numerics;
using VulkanStory.Contracts;

namespace VulkanStory.Game;

internal static class MenuHandMesh
{
    // Original, faceted closed hands with short cloth cuffs. The grip pose sits
    // inside the palm; OpenXR grip -Z points from wrist toward the knuckles.
    internal static MeshUploadData Create(bool left)
    {
        List<float> xyz = [], uv = [];
        List<byte> rgba = [];
        List<int> indices = [];
        Vector3 skin = new(205, 145, 102), cloth = new(62, 91, 94), trim = new(123, 122, 88);
        Box(new(-.040f, -.027f, -.052f), new(.036f, .033f, .045f), skin);
        Box(new(-.038f, -.031f, -.081f), new(.034f, .028f, -.044f), skin * .94f);
        Box(new(.027f, -.018f, -.066f), new(.053f, .038f, -.011f), skin * 1.04f);
        Box(new(-.042f, -.031f, .036f), new(.038f, .032f, .092f), cloth);
        Box(new(-.043f, -.033f, .035f), new(.039f, .034f, .048f), trim);
        return new MeshUploadData
        {
            VerticesCount = xyz.Count / 3, IndicesCount = indices.Count, xyz = xyz.ToArray(),
            Uv = uv.ToArray(), Rgba = rgba.ToArray(), Indices = indices.ToArray(),
        };

        void Box(Vector3 min, Vector3 max, Vector3 color)
        {
            Vector3 P(int x, int y, int z) => new(x == 0 ? min.X : max.X,
                y == 0 ? min.Y : max.Y, z == 0 ? min.Z : max.Z);
            Face(P(0, 1, 0), P(1, 1, 0), P(1, 1, 1), P(0, 1, 1), 1);
            Face(P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1), .87f);
            Face(P(1, 0, 0), P(0, 0, 0), P(0, 1, 0), P(1, 1, 0), .93f);
            Face(P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), P(0, 1, 0), .76f);
            Face(P(1, 0, 1), P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), .83f);
            Face(P(0, 0, 1), P(1, 0, 1), P(1, 0, 0), P(0, 0, 0), .69f);

            void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float shade)
            {
                int start = xyz.Count / 3;
                Vertex(a); Vertex(left ? b : d); Vertex(c); Vertex(left ? d : b);
                indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);

                void Vertex(Vector3 p)
                {
                    xyz.AddRange([left ? p.X : -p.X, p.Y, p.Z]);
                    uv.AddRange([.5f, .5f]);
                    rgba.AddRange([(byte)(color.X * shade), (byte)(color.Y * shade), (byte)(color.Z * shade), 255]);
                }
            }
        }
    }
}
