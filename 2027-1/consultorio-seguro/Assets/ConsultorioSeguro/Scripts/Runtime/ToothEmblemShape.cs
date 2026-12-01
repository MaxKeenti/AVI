using System.Collections.Generic;
using UnityEngine;

namespace ConsultorioSeguroNuevo
{
    /// <summary>Contorno del emblema dental de la recepción, compartido por el letrero 3D y los menús.</summary>
    public static class ToothEmblemShape
    {
        static readonly Vector2[] Points =
        {
            new Vector2(0, .63f), new Vector2(-.36f, .83f), new Vector2(-.68f, .58f), new Vector2(-.69f, .18f),
            new Vector2(-.49f, -.23f), new Vector2(-.33f, -.86f), new Vector2(-.19f, -.79f), new Vector2(0, -.22f),
            new Vector2(.19f, -.79f), new Vector2(.33f, -.86f), new Vector2(.49f, -.23f), new Vector2(.69f, .18f),
            new Vector2(.68f, .58f), new Vector2(.36f, .83f),
        };

        /// <summary>Curva cerrada Catmull-Rom con 8 muestras por tramo, en unidades del emblema (alto ≈ 1,7).</summary>
        public static List<Vector2> Outline()
        {
            var samples = new List<Vector2>();
            int n = Points.Length;
            for (int i = 0; i < n; i++)
                for (int k = 0; k < 8; k++)
                {
                    float t = k / 8f;
                    Vector2 a = Points[(i + n - 1) % n], b = Points[i], c = Points[(i + 1) % n], d = Points[(i + 2) % n];
                    samples.Add(.5f * ((2 * b) + (-a + c) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (-a + 3 * b - 3 * c + d) * t * t * t));
                }
            return samples;
        }

        /// <summary>
        /// Dibuja el contorno en una textura transparente (trazo blanco con borde suavizado) para teñirla
        /// desde la interfaz. <paramref name="stroke"/> es el grosor relativo a la escala del emblema;
        /// el letrero de recepción usa 0,064.
        /// </summary>
        public static Texture2D Render(int width, int height, float stroke)
        {
            var outline = Outline();
            Vector2 min = outline[0], max = outline[0];
            foreach (var v in outline) { min = Vector2.Min(min, v); max = Vector2.Max(max, v); }
            // Margen para que el trazo no toque el borde de la textura.
            float pad = Mathf.Min(width, height) * .07f;
            float scale = Mathf.Min((width - 2 * pad) / (max.x - min.x), (height - 2 * pad) / (max.y - min.y));
            float half = scale * stroke * .5f;
            Vector2 offset = new Vector2(width * .5f, height * .5f) - (min + max) * .5f * scale;
            var points = new Vector2[outline.Count];
            for (int i = 0; i < points.Length; i++) points[i] = offset + outline[i] * scale;

            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var p = new Vector2(x + .5f, y + .5f);
                    float best = float.MaxValue;
                    for (int i = 0; i < points.Length; i++)
                    {
                        Vector2 a = points[i], ab = points[(i + 1) % points.Length] - a;
                        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
                        float d = (a + ab * t - p).sqrMagnitude;
                        if (d < best) best = d;
                    }
                    float alpha = Mathf.Clamp01(half + .5f - Mathf.Sqrt(best));
                    pixels[y * width + x] = new Color32(255, 255, 255, (byte)(alpha * 255));
                }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = "Emblema dental", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
