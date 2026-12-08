using System;
using System.Collections.Generic;
using UnityEngine;

namespace MixedInitiativePCG
{
    /// <summary>Un mapa candidato que el diseñador puede aceptar o rechazar.</summary>
    public class Proposal
    {
        public string label;
        public string algorithm;
        public int seed;
        public MapGrid grid;
        public Evaluation evaluation;
        public int changedCells;
        public string message;
        /// <summary>Solo en refinamiento: puntaje del mejor mapa tras cada iteración.</summary>
        public List<float> history;
    }

    /// <summary>
    /// Cómo las heurísticas guían el contenido:
    ///  1) Alternativas: generar varias propuestas para la misma región, evaluarlas y ordenarlas (la mejor se recomienda).
    ///  2) Refinamiento (búsqueda local / hill climbing): regenerar repetidamente ventanas pequeñas dentro de la región
    ///     permitida y quedarse con el cambio solo si mejora el puntaje total.
    /// En ambos casos el resultado es una PROPUESTA: el diseñador la compara con el mapa actual y decide.
    /// </summary>
    public static class Optimizer
    {
        public static List<Proposal> Alternatives(
            IList<IMapGenerator> generators, MapGrid current, bool[] editable, int countPerGenerator,
            int baseSeed, Func<MapGrid, Evaluation> evaluate, List<GenerationResult> failures)
        {
            var list = new List<Proposal>();
            for (int g = 0; g < generators.Count; g++)
            {
                var gen = generators[g];
                for (int k = 0; k < countPerGenerator; k++)
                {
                    int seed = unchecked(baseSeed + k * 7919 + g * 104729);
                    var r = gen.Generate(new GenerationRequest { current = current, editable = editable, seed = seed });
                    if (!r.success)
                    {
                        failures?.Add(r);
                        continue;
                    }
                    list.Add(new Proposal
                    {
                        label = $"{gen.Name} · semilla {seed}",
                        algorithm = gen.Name,
                        seed = seed,
                        grid = r.grid,
                        evaluation = evaluate(r.grid),
                        changedCells = r.grid.CountDifferences(current),
                        message = r.message
                    });
                }
            }
            list.Sort((a, b) => b.evaluation.total.CompareTo(a.evaluation.total));
            return list;
        }

        public static Proposal Refine(
            IList<IMapGenerator> generators, MapGrid current, bool[] allowed, int iterations, int window,
            int seed, Func<MapGrid, Evaluation> evaluate, out int improvements, out int failures)
        {
            improvements = 0;
            failures = 0;
            int W = current.width, H = current.height;

            // Rectángulo que contiene las celdas permitidas.
            int minX = W, minY = H, maxX = -1, maxY = -1;
            for (int i = 0; i < allowed.Length; i++)
            {
                if (!allowed[i]) continue;
                int x = i % W, y = i / W;
                minX = Mathf.Min(minX, x); maxX = Mathf.Max(maxX, x);
                minY = Mathf.Min(minY, y); maxY = Mathf.Max(maxY, y);
            }

            var best = current.Clone();
            var bestEval = evaluate(best);
            var history = new List<float> { bestEval.total };
            var names = new List<string>();
            foreach (var g in generators) names.Add(g.Name);

            if (maxX < 0)
                return new Proposal { label = "Refinado", grid = best, evaluation = bestEval, history = history, message = "Sin celdas permitidas." };

            var rng = new System.Random(seed);
            int bw = maxX - minX + 1, bh = maxY - minY + 1;
            var mask = new bool[allowed.Length];

            for (int it = 0; it < iterations; it++)
            {
                // Ventana aleatoria dentro de la región permitida.
                int w = Mathf.Min(window, bw), h = Mathf.Min(window, bh);
                int x0 = rng.Next(minX, maxX - w + 2);
                int y0 = rng.Next(minY, maxY - h + 2);
                bool any = false;
                Array.Clear(mask, 0, mask.Length);
                for (int y = y0; y < y0 + h; y++)
                    for (int x = x0; x < x0 + w; x++)
                    {
                        int i = y * W + x;
                        if (!allowed[i]) continue;
                        mask[i] = true;
                        any = true;
                    }
                if (!any)
                {
                    history.Add(bestEval.total);
                    continue;
                }

                // Se alterna entre los algoritmos disponibles (si se eligieron ambos).
                var gen = generators[it % generators.Count];
                var r = gen.Generate(new GenerationRequest { current = best, editable = mask, seed = rng.Next() });
                if (!r.success)
                {
                    failures++;
                    history.Add(bestEval.total);
                    continue;
                }

                var e = evaluate(r.grid);
                if (e.total > bestEval.total + 1e-5f)
                {
                    best = r.grid;
                    bestEval = e;
                    improvements++;
                }
                history.Add(bestEval.total);
            }

            return new Proposal
            {
                label = $"Refinado ({string.Join("+", names)}) · {improvements} mejora(s) en {iterations} iteraciones",
                algorithm = string.Join("+", names),
                seed = seed,
                grid = best,
                evaluation = bestEval,
                changedCells = best.CountDifferences(current),
                history = history,
                message = $"Búsqueda local: {improvements} cambios aceptados, {failures} intentos fallidos (contradicción)."
            };
        }
    }
}
