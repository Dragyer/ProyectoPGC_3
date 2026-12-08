using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace MixedInitiativePCG.EditorTools
{
    /// <summary>
    /// Crea los assets de ejemplo: sprites de placeholder (dos estilos), dos TileSets y dos configuraciones
    /// (Mazmorras y Cuevas). NO sobrescribe assets existentes, así que se puede ejecutar varias veces sin
    /// perder cambios hechos a mano. Todo lo que crea se puede cambiar luego desde el Inspector.
    /// </summary>
    public static class ExampleAssetsCreator
    {
        const string Root = "Assets/MixedInitiativePCG";
        const string ExamplesDir = Root + "/Examples";
        const string DataDir = Root + "/Data";
        const int Size = 16;

        struct Palette
        {
            public Color32 wall, wallDark, floor, floorDot, door, doorDark, entrance, exit, exitDark, gold, goldDark, enemy, enemyDark;
        }

        [MenuItem("Tools/PCG Mazmorras/Crear o actualizar assets de ejemplo", priority = 20)]
        static void CreateAllMenu()
        {
            var cfg = CreateAll();
            if (cfg != null)
            {
                Selection.activeObject = cfg;
                EditorGUIUtility.PingObject(cfg);
            }
        }

        public static PCGConfig CreateAll()
        {
            EnsureFolder(DataDir + "/Sprites_Clasico");
            EnsureFolder(DataDir + "/Sprites_Hielo");

            var classic = CreateSprites(DataDir + "/Sprites_Clasico", ClassicPalette());
            var ice = CreateSprites(DataDir + "/Sprites_Hielo", IcePalette());

            var tsClassic = CreateTileSet(DataDir + "/TileSet_Clasico.asset", classic, ClassicPalette());
            CreateTileSet(DataDir + "/TileSet_Hielo.asset", ice, IcePalette());

            var dungeon = CreateConfig(DataDir + "/Config_Mazmorras.asset", tsClassic, MarkovContext.LeftUp, "dungeon_01", "dungeon_02");
            CreateConfig(DataDir + "/Config_Cuevas.asset", tsClassic, MarkovContext.LeftUpDiagonal, "cave_01");

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[PCG] Assets de ejemplo listos en " + DataDir);
            return dungeon;
        }

        // ------------------------------------------------------------------ assets

        static TileSet CreateTileSet(string path, Dictionary<string, Sprite> sprites, Palette p)
        {
            var existing = AssetDatabase.LoadAssetAtPath<TileSet>(path);
            if (existing != null) return existing;

            var ts = ScriptableObject.CreateInstance<TileSet>();
            ts.tiles = new List<TileDefinition>
            {
                Def("Muro", "#", false, TileRole.Generic, true, p.wall, sprites["muro"]),
                Def("Suelo", ".", true, TileRole.Generic, true, p.floor, sprites["suelo"]),
                Def("Puerta", "+", true, TileRole.Door, true, p.door, sprites["puerta"]),
                Def("Entrada", "E", true, TileRole.Entrance, false, p.entrance, sprites["entrada"]),
                Def("Salida", "S", true, TileRole.Exit, false, p.exit, sprites["salida"]),
                Def("Tesoro", "$", true, TileRole.Treasure, true, p.gold, sprites["tesoro"]),
                Def("Enemigo", "M", true, TileRole.Enemy, true, p.enemy, sprites["enemigo"]),
            };
            AssetDatabase.CreateAsset(ts, path);
            return ts;
        }

        static TileDefinition Def(string name, string symbol, bool walkable, TileRole role, bool generatable, Color color, Sprite sprite)
        {
            return new TileDefinition
            {
                name = name,
                symbol = symbol,
                walkable = walkable,
                role = role,
                generatable = generatable,
                color = color,
                sprite = sprite
            };
        }

        static PCGConfig CreateConfig(string path, TileSet ts, MarkovContext ctx, params string[] examples)
        {
            var existing = AssetDatabase.LoadAssetAtPath<PCGConfig>(path);
            if (existing != null) return existing;

            var cfg = ScriptableObject.CreateInstance<PCGConfig>();
            cfg.tileSet = ts;
            cfg.markovContext = ctx;
            cfg.trainingExamples = new List<TextAsset>();
            foreach (var e in examples)
            {
                var ta = AssetDatabase.LoadAssetAtPath<TextAsset>($"{ExamplesDir}/{e}.txt");
                if (ta != null) cfg.trainingExamples.Add(ta);
                else Debug.LogWarning($"[PCG] No se encontró la matriz de entrenamiento {ExamplesDir}/{e}.txt");
            }
            AssetDatabase.CreateAsset(cfg, path);
            return cfg;
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        // ------------------------------------------------------------------ sprites procedurales

        static Dictionary<string, Sprite> CreateSprites(string dir, Palette p)
        {
            return new Dictionary<string, Sprite>
            {
                { "muro", CreateSprite(dir, "muro", (x, y) => Wall(x, y, p)) },
                { "suelo", CreateSprite(dir, "suelo", (x, y) => Floor(x, y, p)) },
                { "puerta", CreateSprite(dir, "puerta", (x, y) => Door(x, y, p)) },
                { "entrada", CreateSprite(dir, "entrada", (x, y) => Entrance(x, y, p)) },
                { "salida", CreateSprite(dir, "salida", (x, y) => Exit(x, y, p)) },
                { "tesoro", CreateSprite(dir, "tesoro", (x, y) => Treasure(x, y, p)) },
                { "enemigo", CreateSprite(dir, "enemigo", (x, y) => Enemy(x, y, p)) },
            };
        }

        static Sprite CreateSprite(string dir, string name, Func<int, int, Color32> painter)
        {
            string assetPath = $"{dir}/{name}.png";
            var existing = AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
            if (existing != null) return existing;

            var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            var px = new Color32[Size * Size];
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                    px[y * Size + x] = painter(x, y);
            tex.SetPixels32(px);
            tex.Apply();

            string fullPath = Path.Combine(Directory.GetParent(Application.dataPath).FullName, assetPath);
            File.WriteAllBytes(fullPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            var importer = (TextureImporter)AssetImporter.GetAtPath(assetPath);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spritePixelsPerUnit = Size;
            importer.filterMode = FilterMode.Point;
            importer.mipmapEnabled = false;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.alphaIsTransparency = true;
            importer.SaveAndReimport();

            return AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
        }

        static Palette ClassicPalette() => new Palette
        {
            wall = new Color32(88, 88, 100, 255), wallDark = new Color32(52, 52, 64, 255),
            floor = new Color32(196, 170, 128, 255), floorDot = new Color32(172, 146, 106, 255),
            door = new Color32(140, 90, 45, 255), doorDark = new Color32(90, 56, 28, 255),
            entrance = new Color32(60, 200, 90, 255),
            exit = new Color32(80, 120, 230, 255), exitDark = new Color32(40, 70, 160, 255),
            gold = new Color32(240, 200, 60, 255), goldDark = new Color32(170, 120, 30, 255),
            enemy = new Color32(210, 50, 50, 255), enemyDark = new Color32(120, 20, 20, 255),
        };

        static Palette IcePalette() => new Palette
        {
            wall = new Color32(70, 110, 160, 255), wallDark = new Color32(38, 66, 108, 255),
            floor = new Color32(214, 234, 246, 255), floorDot = new Color32(186, 212, 230, 255),
            door = new Color32(120, 170, 200, 255), doorDark = new Color32(66, 106, 140, 255),
            entrance = new Color32(40, 190, 150, 255),
            exit = new Color32(130, 90, 210, 255), exitDark = new Color32(80, 50, 150, 255),
            gold = new Color32(250, 230, 120, 255), goldDark = new Color32(200, 160, 50, 255),
            enemy = new Color32(240, 120, 40, 255), enemyDark = new Color32(150, 66, 20, 255),
        };

        // Nota: en Texture2D la fila y = 0 es la de ABAJO.

        static Color32 Wall(int x, int y, Palette p)
        {
            bool mortarRow = y % 4 == 0;
            int offset = (y / 4) % 2 == 0 ? 0 : 4;
            bool mortarCol = (x + offset) % 8 == 0;
            return mortarRow || mortarCol ? p.wallDark : p.wall;
        }

        static Color32 Floor(int x, int y, Palette p)
        {
            if (x == 0 || y == 0) return Color32.Lerp(p.floor, p.floorDot, 0.6f);
            return (x * 7 + y * 13) % 11 == 0 ? p.floorDot : p.floor;
        }

        static Color32 Door(int x, int y, Palette p)
        {
            if (x < 3 || x > 12 || y > 13) return Floor(x, y, p);
            if (x == 3 || x == 12 || y == 13 || x == 7) return p.doorDark;
            if (x == 10 && (y == 6 || y == 7)) return p.gold;
            return p.door;
        }

        static Color32 Entrance(int x, int y, Palette p)
        {
            if (x == 0 || y == 0 || x == Size - 1 || y == Size - 1) return p.entrance;
            // Flecha hacia arriba.
            if (y >= 8 && y <= 13 && Mathf.Abs(x - 7.5f) <= 13 - y + 0.5f) return p.entrance;
            if (y >= 2 && y < 8 && x >= 6 && x <= 9) return p.entrance;
            return Floor(x, y, p);
        }

        static Color32 Exit(int x, int y, Palette p)
        {
            if (x < 2 || x > 13 || y < 2 || y > 13) return Floor(x, y, p);
            int step = (y - 2) / 3;
            if (x >= 2 + step * 3) return step % 2 == 0 ? p.exit : p.exitDark;
            return p.exitDark;
        }

        static Color32 Treasure(int x, int y, Palette p)
        {
            if (x < 3 || x > 12 || y < 3 || y > 11) return Floor(x, y, p);
            if (x == 3 || x == 12 || y == 3 || y == 11 || y == 8) return p.goldDark;
            if ((x == 7 || x == 8) && y >= 6 && y <= 9) return p.goldDark;
            return p.gold;
        }

        static Color32 Enemy(int x, int y, Palette p)
        {
            float dx = x - 7.5f, dy = y - 7.5f;
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            if (r > 6f) return Floor(x, y, p);
            if (r > 5.1f) return p.enemyDark;
            if ((x == 5 || x == 6 || x == 9 || x == 10) && (y == 8 || y == 9)) return new Color32(255, 255, 255, 255);
            if (y == 5 && x >= 6 && x <= 9) return p.enemyDark;
            return p.enemy;
        }
    }
}
