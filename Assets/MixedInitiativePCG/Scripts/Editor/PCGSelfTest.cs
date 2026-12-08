using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace MixedInitiativePCG.EditorTools
{
    /// <summary>
    /// Autoprueba (Tools ▸ PCG Mazmorras ▸ Ejecutar autoprueba): genera con WFC y Markov sobre todas las
    /// configuraciones del proyecto y verifica que la regeneración parcial NUNCA cambie celdas protegidas
    /// ni celdas fuera de la región. Útil para la defensa y para comprobar matrices de entrenamiento nuevas.
    /// </summary>
    public static class PCGSelfTest
    {
        [MenuItem("Tools/PCG Mazmorras/Ejecutar autoprueba", priority = 40)]
        public static void Run()
        {
            var guids = AssetDatabase.FindAssets("t:PCGConfig");
            if (guids.Length == 0)
            {
                Debug.LogWarning("[PCG] No hay PCGConfig. Usa Tools ▸ PCG Mazmorras ▸ Crear o actualizar assets de ejemplo.");
                return;
            }

            int failures = 0;
            foreach (var g in guids)
            {
                var cfg = AssetDatabase.LoadAssetAtPath<PCGConfig>(AssetDatabase.GUIDToAssetPath(g));
                if (cfg == null || cfg.tileSet == null) continue;
                foreach (Algorithm algo in new[] { Algorithm.WFC, Algorithm.Markov })
                    failures += TestConfig(cfg, algo);
            }

            failures += TestContradiction();

            if (failures == 0) Debug.Log("[PCG] Autoprueba OK: ninguna celda protegida o fuera de región fue modificada.");
            else Debug.LogError($"[PCG] Autoprueba: {failures} problema(s). Revisa los mensajes anteriores.");
        }

        static int TestConfig(PCGConfig cfg, Algorithm algo)
        {
            var sb = new StringBuilder();
            int problems = 0;
            IMapGenerator gen;
            try { gen = GeneratorFactory.Create(algo, cfg, null); }
            catch (System.Exception e)
            {
                Debug.LogError($"[PCG] {cfg.name}/{algo}: {e.Message}");
                return 1;
            }

            int W = cfg.defaultWidth, H = cfg.defaultHeight;
            int wall = Mathf.Max(0, cfg.tileSet.IndexOfSymbol(cfg.defaultFillSymbol));
            int floor = cfg.tileSet.IndexOfSymbol('.');
            int entrance = FindRole(cfg.tileSet, TileRole.Entrance);
            int exit = FindRole(cfg.tileSet, TileRole.Exit);

            // 1) Mapa completo con entrada y salida protegidas.
            var map = new MapGrid(W, H, wall);
            var locked = new bool[W * H];
            if (entrance >= 0) { map[2, H / 2] = entrance; locked[map.Index(2, H / 2)] = true; }
            if (exit >= 0) { map[W - 3, H / 2] = exit; locked[map.Index(W - 3, H / 2)] = true; }
            if (floor >= 0)
            {
                // El diseñador "pinta" suelo junto a la entrada y la salida para que no queden encerradas.
                Paint(map, locked, 3, H / 2, floor);
                Paint(map, locked, W - 4, H / 2, floor);
            }

            var editable = new bool[W * H];
            for (int i = 0; i < editable.Length; i++) editable[i] = !locked[i];
            var r = gen.Generate(new GenerationRequest { current = map, editable = editable, seed = 1234 });
            sb.Append($"{cfg.name}/{algo} · mapa completo: {(r.success ? "OK" : "FALLÓ")} ({r.message})");
            if (r.success)
            {
                problems += CheckUntouched(map, r.grid, editable, sb);
                var e = MapEvaluator.Evaluate(r.grid, cfg.tileSet, cfg.heuristics);
                sb.Append($" · puntaje {e.total * 100f:0.0}");
                map = r.grid;
            }

            // 2) Regeneración parcial de una región central, con algunas celdas protegidas dentro.
            var region = new RectInt(W / 4, H / 4, W / 2, H / 2);
            locked[map.Index(region.x + 1, region.y + 1)] = true;
            locked[map.Index(region.x + 2, region.y + 1)] = true;
            var mask = new bool[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    mask[map.Index(x, y)] = region.Contains(new Vector2Int(x, y)) && !locked[map.Index(x, y)];

            var r2 = gen.Generate(new GenerationRequest { current = map, editable = mask, seed = 99 });
            sb.Append($"\n   regeneración parcial: {(r2.success ? "OK" : "FALLÓ")} ({r2.message})");
            if (r2.success) problems += CheckUntouched(map, r2.grid, mask, sb);

            if (problems > 0) Debug.LogError("[PCG] " + sb);
            else Debug.Log("[PCG] " + sb);
            return problems;
        }

        /// <summary>
        /// Contradicción forzada: con un tablero de ajedrez como ejemplo, junto a '#' solo puede ir '.' y viceversa.
        /// Una celda libre entre un '#' (izquierda) y un '.' (derecha) no tiene solución: WFC debe detectarlo,
        /// informarlo y no devolver ningún mapa.
        /// </summary>
        static int TestContradiction()
        {
            var set = ScriptableObject.CreateInstance<TileSet>();
            set.tiles = new List<TileDefinition>
            {
                new TileDefinition { name = "A", symbol = "#", walkable = false },
                new TileDefinition { name = "B", symbol = ".", walkable = true },
            };
            var example = TrainingParser.Parse("#.#.#\n.#.#.\n#.#.#\n.#.#.", set, "ajedrez", null);
            var wfc = new WFCGenerator(false, 10);
            wfc.Train(new List<MapGrid> { example }, set);

            var map = new MapGrid(3, 1, 0);
            map[0, 0] = 0; // '#'
            map[2, 0] = 1; // '.'
            var r = wfc.Generate(new GenerationRequest { current = map, editable = new[] { false, true, false }, seed = 1 });
            Object.DestroyImmediate(set);

            if (!r.success && r.grid == null && r.conflicts.Count == 1)
            {
                Debug.Log("[PCG] Contradicción forzada detectada e informada ✔ → " + r.message);
                return 0;
            }
            Debug.LogError("[PCG] La contradicción forzada NO se detectó correctamente.");
            return 1;
        }

        static void Paint(MapGrid map, bool[] locked, int x, int y, int tile)
        {
            if (!map.InBounds(x, y)) return;
            map[x, y] = tile;
            locked[map.Index(x, y)] = true;
        }

        static int CheckUntouched(MapGrid before, MapGrid after, bool[] editable, StringBuilder sb)
        {
            int bad = 0;
            for (int i = 0; i < before.cells.Length; i++)
                if (!editable[i] && before.cells[i] != after.cells[i]) bad++;
            sb.Append(bad == 0 ? " · protegidas intactas ✔" : $" · ✖ {bad} celdas protegidas modificadas");
            return bad > 0 ? 1 : 0;
        }

        static int FindRole(TileSet set, TileRole role)
        {
            for (int i = 0; i < set.Count; i++) if (set.tiles[i].role == role) return i;
            return -1;
        }
    }
}
