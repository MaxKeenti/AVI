using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ConsultorioSeguroNuevo.Editor
{
    // Identidad institucional en el acceso: vinil con los logotipos en el ventanal (IPN a la izquierda,
    // UPIICSA a la derecha, como en la portada) y un tótem con la portada del documento del proyecto.
    // Se aplica sobre la escena existente.
    public static partial class ClinicBuilder
    {
        const string LogoFolder = "Assets/ConsultorioSeguro/Carteles";
        const string LobbyName = "Recepción · 150 m²";

        [MenuItem("Consultorio Seguro/Colocar identidad institucional en el acceso")]
        public static void PlaceFacadeLogos()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (scene.path != ScenePath) scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(ScenePath, UnityEditor.SceneManagement.OpenSceneMode.Single);
            mats.Clear(); meshes.Clear();
            SetupFont();
            AddFacadeLogos();
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("CONSULTORIO_IDENTIDAD · Logotipos y portada del proyecto colocados en el acceso.");
        }

        static void AddFacadeLogos()
        {
            var lobby = Object.FindObjectsByType<Transform>(FindObjectsInactive.Include)
                .FirstOrDefault(t => t.name == LobbyName && t.Cast<Transform>().Any(c => c.name == "Ventana con vidrio y marco"));
            if (!lobby) return;
            // Paño interior de cada ventanal (entre el acceso, x = ±1.3, y el montante central, x = ±4.4),
            // pegado por fuera del vidrio (z = -7, grosor 0.018).
            FacadeLogo(lobby, "IPN", new Vector3(-2.85f, 1.55f, -7.011f));
            FacadeLogo(lobby, "UPIICSA", new Vector3(2.85f, 1.55f, -7.011f));
            CoverTotem(lobby);
        }

        // Tótem dentro de la recepción, a la izquierda del paso de la puerta: desde el punto de partida
        // (0, -9) queda a ~32° a través del vidrio, dentro del campo visual, sin tapar el vinil del IPN
        // ni el paso hacia el registro. Girado hacia la entrada; su frente es el -Z local.
        static void CoverTotem(Transform lobby)
        {
            const string totemName = "Tótem · portada del proyecto";
            foreach (var old in lobby.Cast<Transform>().Where(t => t.name == totemName).ToArray()) Object.DestroyImmediate(old.gameObject);
            var page = LogoTexture("Portada del proyecto.png", false);
            if (!page) return;
            var sageFace = Material("Salvia mate", new Color(.52f, .62f, .55f), .2f);
            var baseMetal = Material("Aluminio oscuro", new Color(.1f, .145f, .14f), .45f, .55f);
            var paper = Material("Marco blanco del tótem", new Color(.96f, .96f, .94f), .3f);

            var totem = Group(totemName, lobby, new Vector3(-1.9f, 0, -6.0f));
            totem.localRotation = Quaternion.Euler(0, -32, 0);
            Box("Base del tótem", totem, new Vector3(0, .02f, 0), new Vector3(1.10f, .04f, .50f), baseMetal, false, .01f);
            Box("Cuerpo del tótem", totem, new Vector3(0, 1.07f, 0), new Vector3(1.0f, 2.06f, .08f), sageFace, true, .015f);
            Text(totem, "DEFINICIÓN DEL PROYECTO", new Vector3(0, 1.93f, -.042f), .9f, .16f, .07f, new Color(.95f, .95f, .90f));
            Box("Marco de la portada", totem, new Vector3(0, 1.20f, -.045f), new Vector3(.90f, 1.16f, .012f), paper, false, .004f);

            // Hoja carta: 0.85 × 1.10 m conserva la proporción 8.5 × 11 de la página.
            var material = AssetDatabase.LoadAssetAtPath<Material>($"{LogoFolder}/Portada del proyecto.mat");
            if (!material) { material = new Material(Shader.Find("Universal Render Pipeline/Lit")); AssetDatabase.CreateAsset(material, $"{LogoFolder}/Portada del proyecto.mat"); }
            material.SetTexture("_BaseMap", page);
            material.SetColor("_BaseColor", Color.white);
            material.SetFloat("_Smoothness", .15f);
            material.SetFloat("_Metallic", 0);
            EditorUtility.SetDirty(material);
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "Portada del proyecto";
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.transform.SetParent(totem, false);
            quad.transform.localPosition = new Vector3(0, 1.20f, -.053f);
            quad.transform.localScale = new Vector3(.85f, .85f * page.height / page.width, 1);
            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        static Texture2D LogoTexture(string file, bool transparent)
        {
            string texturePath = $"{LogoFolder}/{file}";
            var importer = (TextureImporter)AssetImporter.GetAtPath(texturePath);
            // La imagen pudo copiarse con Unity en segundo plano: se importa aquí si aún no lo está.
            if (importer == null && System.IO.File.Exists(texturePath))
            {
                AssetDatabase.ImportAsset(texturePath, ImportAssetOptions.ForceSynchronousImport);
                importer = (TextureImporter)AssetImporter.GetAtPath(texturePath);
            }
            if (importer == null) { Debug.LogWarning("Falta la imagen " + texturePath); return null; }
            if (importer.alphaIsTransparency != transparent || importer.wrapMode != TextureWrapMode.Clamp || importer.maxTextureSize != 2048)
            {
                // Sin compresión: el texto de la portada debe leerse con nitidez.
                importer.alphaIsTransparency = transparent; importer.wrapMode = TextureWrapMode.Clamp;
                importer.anisoLevel = 16; importer.maxTextureSize = 2048;
                importer.textureCompression = TextureImporterCompression.Uncompressed; importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
        }

        static void FacadeLogo(Transform lobby, string name, Vector3 position)
        {
            string objectName = "Vinil · logotipo " + name;
            foreach (var old in lobby.Cast<Transform>().Where(t => t.name == objectName).ToArray()) Object.DestroyImmediate(old.gameObject);

            var texture = LogoTexture($"Logo {name}.png", true);
            if (!texture) return;

            string materialPath = $"{LogoFolder}/Vinil {name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (!material) { material = new Material(Shader.Find("Universal Render Pipeline/Lit")); AssetDatabase.CreateAsset(material, materialPath); }
            material.SetTexture("_BaseMap", texture);
            material.SetColor("_BaseColor", Color.white);
            material.SetFloat("_Smoothness", .55f);
            material.SetFloat("_Metallic", 0);
            // Recorte por alfa y doble cara: desde dentro se ve el reverso del vinil, como en un aparador real.
            material.SetFloat("_AlphaClip", 1); material.SetFloat("_Cutoff", .5f); material.EnableKeyword("_ALPHATEST_ON");
            material.SetFloat("_Cull", (float)CullMode.Off);
            material.SetOverrideTag("RenderType", "TransparentCutout");
            material.renderQueue = (int)RenderQueue.AlphaTest;
            EditorUtility.SetDirty(material);

            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = objectName;
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.transform.SetParent(lobby, false);
            quad.transform.localPosition = position;
            quad.transform.localRotation = Quaternion.identity; // el quad mira hacia -Z: hacia la calle
            // 1.6 m de alto dentro del paño de 3.1 × 2.8 m. La proporción sale de la imagen original:
            // Unity redimensiona las texturas que no son potencia de dos (549 × 945 → 512 × 1024).
            const float height = 1.6f;
            var importer = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture));
            importer.GetSourceTextureWidthAndHeight(out int sourceWidth, out int sourceHeight);
            quad.transform.localScale = new Vector3(height * sourceWidth / sourceHeight, height, 1);
            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }
    }
}
