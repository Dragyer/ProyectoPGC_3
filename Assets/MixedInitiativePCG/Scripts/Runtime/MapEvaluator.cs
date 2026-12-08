using System;
using System.Collections.Generic;
using UnityEngine;

namespace MixedInitiativePCG
{
    [Serializable]
    public class HeuristicSettings
    {
        [Tooltip("H1 · Conectividad: el suelo transitable debe formar una sola zona.")]
        [Range(0f, 1f)] public float connectivityWeight = 1f;

        [Tooltip("H2 · Recorrido: debe existir un camino de la entrada a la salida, y que no sea trivial.")]
        [Range(0f, 1f)] public float pathWeight = 1f;

        [Tooltip("H3 · Proporción de suelo: ni un bloque de muro ni un descampado.")]
        [Range(0f, 1f)] public float floorRatioWeight = 0.5f;

        [Tooltip("H4 · Accesibilidad del contenido: tesoros y enemigos alcanzables desde la entrada.")]
        [Range(0f, 1f)] public float contentWeight = 0.75f;

        [Range(0f, 1f)] public float minFloorRatio = 0.35f;
        [Range(0f, 1f)] public float maxFloorRatio = 0.55f;

        [Tooltip("Largo del camino entrada→salida (como fracción de ancho+alto) que ya recibe puntaje completo.")]
        [Range(0.1f, 2f)] public float targetPathFraction = 0.6f;
    }

    public class HeuristicScore
    {
        public string name;
        public float value;   // 0..1
        public float weight;
        public string detail;
    }

    public class Evaluation
    {
        public List<HeuristicScore> scores = new List<HeuristicScore>();
        /// <summary>Promedio ponderado de las heurísticas, 0..1.</summary>
        public float total;
    }

    /// <summary>
    /// Heurísticas cuantificables de "buena mazmorra". Cada una devuelve un valor entre 0 y 1 y se combinan con
    /// un PROMEDIO PONDERADO (pesos editables en la ventana). Usan los roles y la propiedad 'walkable' de los
    /// tiles, no símbolos concretos, por lo que funcionan con cualquier TileSet.
    /// </summary>
    public static class MapEvaluator
    {
        static readonly int[] DX = { 0, 1, 0, -1 };
        static readonly int[] DY = { -1, 0, 1, 0 };

        public const string Connectivity = "Conectividad";
        public const string Path = "Recorrido entrada→salida";
        public const string FloorRatio = "Proporción de suelo";
        public const string Content = "Accesibilidad de contenido";

        public static Evaluation Evaluate(MapGrid g, TileSet set, HeuristicSettings hs)
        {
            int W = g.width, H = g.height, N = W * H;
            var walk = new bool[N];
            var entrances = new List<int>();
            var exits = new List<int>();
            var content = new List<int>();
            int walkCount = 0;

            for (int i = 0; i < N; i++)
            {
                var def = set != null ? set.Get(g.cells[i]) : null;
                if (def == null) continue;
                walk[i] = def.walkable;
                if (walk[i]) walkCount++;
                if (def.role == TileRole.Entrance) entrances.Add(i);
                else if (def.role == TileRole.Exit) exits.Add(i);
                else if (def.role == TileRole.Treasure || def.role == TileRole.Enemy) content.Add(i);
            }

            var eval = new Evaluation();

            // ---------------- H1: Conectividad ----------------
            // Componentes conexas (4-vecindad) del suelo transitable. Valor = tamaño de la mayor / total transitable.
            var comp = new int[N];
            for (int i = 0; i < N; i++) comp[i] = -1;
            int components = 0, largestSize = 0, largestId = -1;
            var queue = new Queue<int>();
            for (int i = 0; i < N; i++)
            {
                if (!walk[i] || comp[i] >= 0) continue;
                int size = Flood(i, components, walk, comp, W, H, queue);
                if (size > largestSize)
                {
                    largestSize = size;
                    largestId = components;
                }
                components++;
            }
            float conn = walkCount == 0 ? 0f : (float)largestSize / walkCount;
            eval.scores.Add(new HeuristicScore
            {
                name = Connectivity,
                value = conn,
                weight = hs.connectivityWeight,
                detail = walkCount == 0 ? "No hay suelo transitable" : $"{components} zona(s); la mayor reúne el {conn * 100f:0}% del suelo"
            });

            // ---------------- H2: Recorrido entrada → salida ----------------
            // 0 si falta entrada/salida o no están conectadas. Si lo están: 0.6 por existir el camino +
            // hasta 0.4 según su largo (caminos más largos = más exploración). Penaliza entradas/salidas repetidas.
            float pathValue;
            string pathDetail;
            int[] dist = null;
            if (entrances.Count == 0 || exits.Count == 0)
            {
                pathValue = 0f;
                pathDetail = "Falta " + (entrances.Count == 0 ? "entrada" : "salida") + " (colócala con el pincel)";
            }
            else
            {
                dist = Bfs(entrances, walk, W, H, queue);
                int best = int.MaxValue;
                foreach (var e in exits)
                    if (dist[e] >= 0 && dist[e] < best) best = dist[e];
                if (best == int.MaxValue)
                {
                    pathValue = 0f;
                    pathDetail = "La entrada y la salida NO están conectadas";
                }
                else
                {
                    float target = Mathf.Max(1f, hs.targetPathFraction * (W + H));
                    pathValue = 0.6f + 0.4f * Mathf.Clamp01(best / target);
                    pathDetail = $"Camino de {best} pasos (objetivo ≥ {target:0})";
                }
                if (entrances.Count > 1 || exits.Count > 1)
                {
                    pathValue *= 0.6f;
                    pathDetail += $"; hay {entrances.Count} entrada(s) y {exits.Count} salida(s), se espera 1 y 1";
                }
            }
            eval.scores.Add(new HeuristicScore { name = Path, value = pathValue, weight = hs.pathWeight, detail = pathDetail });

            // ---------------- H3: Proporción de suelo ----------------
            // 1 dentro del rango deseado; baja linealmente hasta 0 a 25 puntos porcentuales fuera del rango.
            float ratio = N == 0 ? 0f : (float)walkCount / N;
            float lo = Mathf.Min(hs.minFloorRatio, hs.maxFloorRatio), hi = Mathf.Max(hs.minFloorRatio, hs.maxFloorRatio);
            float off = ratio < lo ? lo - ratio : (ratio > hi ? ratio - hi : 0f);
            float ratioValue = 1f - Mathf.Clamp01(off / 0.25f);
            eval.scores.Add(new HeuristicScore
            {
                name = FloorRatio,
                value = ratioValue,
                weight = hs.floorRatioWeight,
                detail = $"{ratio * 100f:0}% transitable (deseado {lo * 100f:0}–{hi * 100f:0}%)"
            });

            // ---------------- H4: Accesibilidad de contenido ----------------
            // Fracción de tesoros/enemigos alcanzables desde la entrada (o desde la zona más grande si no hay entrada).
            float contentValue;
            string contentDetail;
            if (content.Count == 0)
            {
                contentValue = 0.5f;
                contentDetail = "No hay tesoros ni enemigos";
            }
            else
            {
                int reachable = 0;
                foreach (var c in content)
                {
                    bool ok = dist != null ? dist[c] >= 0 : (largestId >= 0 && comp[c] == largestId);
                    if (ok) reachable++;
                }
                contentValue = (float)reachable / content.Count;
                contentDetail = $"{reachable}/{content.Count} tesoros/enemigos alcanzables desde " +
                                (dist != null ? "la entrada" : "la zona principal");
            }
            eval.scores.Add(new HeuristicScore { name = Content, value = contentValue, weight = hs.contentWeight, detail = contentDetail });

            // ---------------- Combinación: promedio ponderado ----------------
            float sumW = 0f, sum = 0f;
            foreach (var s in eval.scores)
            {
                sumW += s.weight;
                sum += s.weight * s.value;
            }
            eval.total = sumW > 0 ? sum / sumW : 0f;
            return eval;
        }

        static int Flood(int start, int id, bool[] walk, int[] comp, int W, int H, Queue<int> queue)
        {
            int size = 0;
            queue.Clear();
            queue.Enqueue(start);
            comp[start] = id;
            while (queue.Count > 0)
            {
                int c = queue.Dequeue();
                size++;
                int cx = c % W, cy = c / W;
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + DX[d], ny = cy + DY[d];
                    if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                    int n = ny * W + nx;
                    if (!walk[n] || comp[n] >= 0) continue;
                    comp[n] = id;
                    queue.Enqueue(n);
                }
            }
            return size;
        }

        /// <summary>Distancias (en pasos) desde varias fuentes; -1 = inalcanzable.</summary>
        static int[] Bfs(List<int> sources, bool[] walk, int W, int H, Queue<int> queue)
        {
            var dist = new int[W * H];
            for (int i = 0; i < dist.Length; i++) dist[i] = -1;
            queue.Clear();
            foreach (var s in sources)
            {
                dist[s] = 0;
                queue.Enqueue(s);
            }
            while (queue.Count > 0)
            {
                int c = queue.Dequeue();
                int cx = c % W, cy = c / W;
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + DX[d], ny = cy + DY[d];
                    if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                    int n = ny * W + nx;
                    if (!walk[n] || dist[n] >= 0) continue;
                    dist[n] = dist[c] + 1;
                    queue.Enqueue(n);
                }
            }
            return dist;
        }
    }
}
