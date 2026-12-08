using System;
using System.Collections.Generic;

namespace MixedInitiativePCG
{
    /// <summary>Qué vecinos ya generados forman el contexto de la cadena de Markov.</summary>
    public enum MarkovContext
    {
        /// <summary>Orden 1: solo el vecino de la izquierda.</summary>
        Left = 1,
        /// <summary>Orden 2: izquierda y arriba.</summary>
        LeftUp = 2,
        /// <summary>Orden 3: izquierda, arriba y diagonal arriba-izquierda.</summary>
        LeftUpDiagonal = 3
    }

    /// <summary>
    /// Cadena de Markov 2D aprendida desde los ejemplos.
    ///
    /// ORDEN DE GENERACIÓN: fila por fila, de arriba hacia abajo y de izquierda a derecha (como se lee un texto).
    /// Así, al generar una celda, sus vecinos de la izquierda, de arriba y de la diagonal ya existen.
    ///
    /// CONTEXTO: configurable (izquierda / izquierda+arriba / izquierda+arriba+diagonal). Se cuentan, en los
    /// ejemplos, cuántas veces aparece cada tile después de cada contexto → P(tile | contexto).
    ///
    /// LÍMITES DEL MAPA: lo que está fuera del mapa se representa con un símbolo especial BORDE, que también se
    /// aprende de los ejemplos. Así la cadena aprende, por ejemplo, que junto al borde casi siempre hay muro.
    ///
    /// BACKOFF: si un contexto nunca se vio en los ejemplos, se usa uno más corto (orden 3 → 2 → 1 → frecuencia
    /// global), así nunca se queda sin opciones.
    ///
    /// REGENERACIÓN PARCIAL: las celdas fuera de la región (o protegidas) se leen como contexto pero no se cambian.
    /// Como la cadena solo mira hacia atrás, con "lookahead" activo también se multiplica por la probabilidad de
    /// que el vecino FIJO de la derecha y el de abajo sigan al tile elegido, para que la región encaje en sus bordes.
    /// </summary>
    public class MarkovGenerator : IMapGenerator
    {
        readonly MarkovContext context;
        readonly bool lookahead;
        readonly double smoothing;

        TileSet tileSet;
        int T;   // número de tiles
        int B;   // símbolo BORDE (= T)
        int S;   // símbolos totales (T + 1)

        Dictionary<long, double[]> table3; // (izq, arriba, diagonal) -> conteos
        Dictionary<long, double[]> table2; // (izq, arriba)
        Dictionary<long, double[]> table1; // (izq)
        double[] table0;                   // frecuencia global
        double[,] rightProb;               // P(vecino derecho = b | tile = a)
        double[,] downProb;                // P(vecino de abajo = b | tile = a)
        bool[] generatable;

        public string Name => "Markov";

        public MarkovGenerator(MarkovContext context, bool lookahead, float smoothing)
        {
            this.context = context;
            this.lookahead = lookahead;
            this.smoothing = Math.Max(1e-4, smoothing);
        }

        int Sym(MapGrid g, int x, int y)
        {
            if (!g.InBounds(x, y)) return B;
            int v = g[x, y];
            return v < 0 || v >= T ? B : v;
        }

        long Key2(int a, int b) => (long)a * S + b;
        long Key3(int a, int b, int c) => ((long)a * S + b) * S + c;

        public void Train(IList<MapGrid> examples, TileSet set)
        {
            tileSet = set;
            T = set.Count;
            B = T;
            S = T + 1;
            table3 = new Dictionary<long, double[]>();
            table2 = new Dictionary<long, double[]>();
            table1 = new Dictionary<long, double[]>();
            table0 = new double[T];
            var rightCount = new double[T, S];
            var downCount = new double[T, S];

            foreach (var ex in examples)
            {
                for (int y = 0; y < ex.height; y++)
                    for (int x = 0; x < ex.width; x++)
                    {
                        int v = ex[x, y];
                        if (v < 0 || v >= T) continue;
                        int L = Sym(ex, x - 1, y), U = Sym(ex, x, y - 1), D = Sym(ex, x - 1, y - 1);
                        Inc(table3, Key3(L, U, D), v);
                        Inc(table2, Key2(L, U), v);
                        Inc(table1, L, v);
                        table0[v] += 1;
                        rightCount[v, Sym(ex, x + 1, y)] += 1;
                        downCount[v, Sym(ex, x, y + 1)] += 1;
                    }
            }

            generatable = new bool[T];
            for (int t = 0; t < T; t++) generatable[t] = set.tiles[t].generatable && table0[t] > 0;

            rightProb = Normalize(rightCount);
            downProb = Normalize(downCount);
        }

        void Inc(Dictionary<long, double[]> table, long key, int tile)
        {
            if (!table.TryGetValue(key, out var counts))
            {
                counts = new double[T];
                table[key] = counts;
            }
            counts[tile] += 1;
        }

        double[,] Normalize(double[,] counts)
        {
            var p = new double[T, S];
            for (int a = 0; a < T; a++)
            {
                double sum = 0;
                for (int b = 0; b < S; b++) sum += counts[a, b];
                for (int b = 0; b < S; b++) p[a, b] = (counts[a, b] + smoothing) / (sum + smoothing * S);
            }
            return p;
        }

        bool HasGeneratable(double[] counts)
        {
            for (int t = 0; t < T; t++)
                if (generatable[t] && counts[t] > 0) return true;
            return false;
        }

        public GenerationResult Generate(GenerationRequest req)
        {
            var res = new GenerationResult { algorithm = Name, attempts = 1 };
            var cur = req.current;
            int W = cur.width, H = cur.height;

            int editableCount = GeneratorFactory.CountEditable(req.editable);
            if (editableCount == 0)
            {
                res.message = "La región no tiene celdas modificables (todas están protegidas o fuera de la selección).";
                return res;
            }
            if (!HasGeneratable(table0))
            {
                res.message = "Ningún tile generable aparece en los ejemplos de entrenamiento.";
                return res;
            }

            var g = cur.Clone();
            var rng = new Random(req.seed);
            var probs = new double[T];
            int order = (int)context;
            int backoffCells = 0;
            int forcedCells = 0;

            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x;
                    if (!req.editable[i]) continue;

                    int L = Sym(g, x - 1, y), U = Sym(g, x, y - 1), D = Sym(g, x - 1, y - 1);

                    // Contexto más largo disponible (backoff si no se vio en los ejemplos).
                    double[] counts;
                    int used;
                    if (order >= 3 && table3.TryGetValue(Key3(L, U, D), out counts) && HasGeneratable(counts)) used = 3;
                    else if (order >= 2 && table2.TryGetValue(Key2(L, U), out counts) && HasGeneratable(counts)) used = 2;
                    else if (table1.TryGetValue(L, out counts) && HasGeneratable(counts)) used = 1;
                    else
                    {
                        counts = table0;
                        used = 0;
                    }
                    if (used < order) backoffCells++;

                    double sum = Fill(probs, counts, g, req.editable, x, y);
                    if (sum <= 0)
                    {
                        // Los vecinos fijos hacen imposible cualquier opción del contexto: se usa la frecuencia global.
                        forcedCells++;
                        sum = Fill(probs, table0, g, req.editable, x, y);
                    }

                    g.cells[i] = Sample(probs, sum, rng);
                }

            res.success = true;
            res.grid = g;
            res.message = $"Markov ({ContextName(context)}) generó {editableCount} celdas; usó un contexto más corto (backoff) en {backoffCells}.";
            if (forcedCells > 0)
                res.message += $" En {forcedCells} celda(s) los vecinos fijos no eran compatibles con el contexto y se usó la frecuencia global.";
            return res;
        }

        double Fill(double[] probs, double[] counts, MapGrid g, bool[] editable, int x, int y)
        {
            int W = g.width, H = g.height;
            double sum = 0;
            for (int t = 0; t < T; t++)
            {
                double p = generatable[t] ? counts[t] : 0;
                if (p > 0 && lookahead)
                {
                    // Vecino derecho: si es el borde o una celda fija, debe poder seguir a 't'.
                    if (x + 1 >= W) p *= rightProb[t, B];
                    else if (!editable[y * W + x + 1]) p *= rightProb[t, Sym(g, x + 1, y)];
                    // Vecino de abajo.
                    if (y + 1 >= H) p *= downProb[t, B];
                    else if (!editable[(y + 1) * W + x]) p *= downProb[t, Sym(g, x, y + 1)];
                }
                probs[t] = p;
                sum += p;
            }
            return sum;
        }

        int Sample(double[] probs, double sum, Random rng)
        {
            if (sum <= 0)
            {
                // Último recurso: cualquier tile generable.
                for (int t = 0; t < T; t++) if (generatable[t]) return t;
                return 0;
            }
            double r = rng.NextDouble() * sum;
            int last = 0;
            for (int t = 0; t < T; t++)
            {
                if (probs[t] <= 0) continue;
                last = t;
                r -= probs[t];
                if (r <= 0) return t;
            }
            return last;
        }

        public static string ContextName(MarkovContext c)
        {
            switch (c)
            {
                case MarkovContext.Left: return "orden 1: izquierda";
                case MarkovContext.LeftUp: return "orden 2: izquierda + arriba";
                default: return "orden 3: izquierda + arriba + diagonal";
            }
        }
    }
}
