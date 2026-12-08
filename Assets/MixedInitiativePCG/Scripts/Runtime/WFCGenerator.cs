using System;
using System.Collections.Generic;
using System.Text;

namespace MixedInitiativePCG
{
    /// <summary>
    /// Wave Function Collapse, modelo "simple tiled" (adyacencia de 1 celda) aprendido desde los ejemplos.
    ///
    /// ENTRENAMIENTO: para cada par de celdas vecinas en los ejemplos se anota "el tile B puede estar en la
    /// dirección d del tile A". También se cuenta la frecuencia de cada tile (peso) y qué tiles tocan el borde.
    ///
    /// GENERACIÓN (sobre una región):
    ///  1. Cada celda editable empieza con todos los tiles generables posibles; las no editables quedan FIJAS
    ///     con su valor actual (incluye lo que pintó el diseñador).
    ///  2. Propagación inicial desde las celdas fijas.
    ///  3. Bucle: OBSERVACIÓN (celda de menor entropía) → SELECCIÓN (tile al azar ponderado por frecuencia)
    ///     → PROPAGACIÓN (se eliminan tiles incompatibles en los vecinos, en cadena).
    ///
    /// CONTRADICCIONES (una celda se queda sin tiles posibles):
    ///  - Si ocurre en la propagación inicial, es "estructural": las celdas fijas son incompatibles entre sí.
    ///    Reintentar no sirve, así que se informa qué celda y qué vecinos fijos causan el problema.
    ///  - Si ocurre durante la búsqueda, se debe a una mala elección aleatoria: se REINICIA la región con
    ///    la misma semilla avanzada (otra secuencia) hasta wfcMaxAttempts veces. Como las regiones son
    ///    pequeñas, reiniciar es barato y más simple que el backtracking. Si todo falla, se informa y el
    ///    mapa NO se modifica.
    ///
    /// Los dominios se guardan como máscaras de bits (ulong), por eso se admiten hasta 64 tipos de tile.
    /// </summary>
    public class WFCGenerator : IMapGenerator
    {
        // Direcciones: 0 = arriba, 1 = derecha, 2 = abajo, 3 = izquierda (y = 0 es la fila de arriba).
        static readonly int[] DX = { 0, 1, 0, -1 };
        static readonly int[] DY = { -1, 0, 1, 0 };

        readonly bool learnBorders;
        readonly int maxAttempts;

        TileSet tileSet;
        int T;
        ulong[,] allowed;      // allowed[d, a] = máscara de tiles que pueden estar en la dirección d de 'a'
        ulong[] edgeAllowed;   // edgeAllowed[d] = tiles que pueden tener el borde del mapa en la dirección d
        double[] weights;      // frecuencia de cada tile en los ejemplos
        ulong generatableMask; // tiles que WFC puede colocar por sí solo

        public string Name => "WFC";

        public WFCGenerator(bool learnBorders, int maxAttempts)
        {
            this.learnBorders = learnBorders;
            this.maxAttempts = Math.Max(1, maxAttempts);
        }

        static ulong Bit(int t) => 1UL << t;

        public void Train(IList<MapGrid> examples, TileSet set)
        {
            tileSet = set;
            T = set.Count;
            if (T > 64) throw new InvalidOperationException("WFC admite como máximo 64 tipos de tile.");

            allowed = new ulong[4, T];
            edgeAllowed = new ulong[4];
            weights = new double[T];

            foreach (var ex in examples)
            {
                for (int y = 0; y < ex.height; y++)
                    for (int x = 0; x < ex.width; x++)
                    {
                        int a = ex[x, y];
                        if (a < 0) continue;
                        weights[a] += 1;
                        for (int d = 0; d < 4; d++)
                        {
                            int nx = x + DX[d], ny = y + DY[d];
                            if (!ex.InBounds(nx, ny))
                            {
                                edgeAllowed[d] |= Bit(a);
                                continue;
                            }
                            int b = ex[nx, ny];
                            if (b >= 0) allowed[d, a] |= Bit(b);
                        }
                    }
            }

            generatableMask = 0;
            for (int t = 0; t < T; t++)
                if (weights[t] > 0 && set.tiles[t].generatable)
                    generatableMask |= Bit(t);
        }

        public GenerationResult Generate(GenerationRequest req)
        {
            var res = new GenerationResult { algorithm = Name };
            var cur = req.current;
            int W = cur.width, H = cur.height, N = W * H;

            if (GeneratorFactory.CountEditable(req.editable) == 0)
            {
                res.message = "La región no tiene celdas modificables (todas están protegidas o fuera de la selección).";
                return res;
            }
            if (generatableMask == 0)
            {
                res.message = "Ningún tile generable aparece en los ejemplos de entrenamiento.";
                return res;
            }

            var rng = new Random(req.seed);
            var dom = new ulong[N];
            var stack = new Stack<int>();
            int lastConflict = -1;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                res.attempts = attempt;

                if (!Initialize(cur, req.editable, dom, stack, out int conflict))
                {
                    res.conflicts.Add(cur.CellOf(conflict));
                    res.message = StructuralMessage(cur, req.editable, conflict);
                    return res;
                }

                if (Run(cur, req.editable, dom, stack, rng, out conflict))
                {
                    var grid = cur.Clone();
                    for (int i = 0; i < N; i++)
                        if (req.editable[i]) grid.cells[i] = LowestBit(dom[i]);
                    res.grid = grid;
                    res.success = true;
                    res.message = attempt == 1
                        ? "WFC completó la región al primer intento."
                        : $"WFC completó la región tras {attempt} intentos ({attempt - 1} contradicción(es) resuelta(s) reiniciando).";
                    return res;
                }
                lastConflict = conflict;
            }

            if (lastConflict >= 0) res.conflicts.Add(cur.CellOf(lastConflict));
            var c = lastConflict >= 0 ? cur.CellOf(lastConflict) : default;
            res.message = $"WFC encontró contradicciones en los {maxAttempts} intentos (la última en ({c.x},{c.y})). " +
                          "El mapa NO se modificó. Prueba otra semilla, agranda la región o desprotege celdas cercanas.";
            return res;
        }

        /// <summary>Prepara los dominios y hace la propagación inicial desde las celdas fijas.</summary>
        bool Initialize(MapGrid cur, bool[] editable, ulong[] dom, Stack<int> stack, out int conflict)
        {
            int W = cur.width, H = cur.height;
            conflict = -1;
            stack.Clear();

            for (int i = 0; i < dom.Length; i++)
            {
                if (!editable[i])
                {
                    int v = cur.cells[i];
                    dom[i] = v >= 0 && v < T ? Bit(v) : 0UL;
                    continue;
                }

                ulong m = generatableMask;
                if (learnBorders)
                {
                    int x = i % W, y = i / W;
                    for (int d = 0; d < 4; d++)
                        if (!cur.InBounds(x + DX[d], y + DY[d])) m &= edgeAllowed[d];
                }
                dom[i] = m;
                if (m == 0)
                {
                    conflict = i;
                    return false;
                }
            }

            for (int i = 0; i < dom.Length; i++)
                if (!editable[i]) stack.Push(i);

            return Propagate(editable, W, H, dom, stack, out conflict);
        }

        bool Run(MapGrid cur, bool[] editable, ulong[] dom, Stack<int> stack, Random rng, out int conflict)
        {
            int W = cur.width, H = cur.height;
            conflict = -1;
            while (true)
            {
                // OBSERVACIÓN: celda no colapsada con menor entropía (con un poco de ruido para desempatar).
                int best = -1;
                double bestH = double.MaxValue;
                for (int i = 0; i < dom.Length; i++)
                {
                    if (!editable[i]) continue;
                    ulong m = dom[i];
                    if ((m & (m - 1)) == 0) continue; // un solo tile posible: ya colapsada
                    double h = Entropy(m) + rng.NextDouble() * 1e-6;
                    if (h < bestH)
                    {
                        bestH = h;
                        best = i;
                    }
                }
                if (best < 0) return true; // todo colapsado

                // SELECCIÓN: tile al azar ponderado por su frecuencia en los ejemplos.
                dom[best] = Bit(WeightedPick(dom[best], rng));

                // PROPAGACIÓN
                stack.Clear();
                stack.Push(best);
                if (!Propagate(editable, W, H, dom, stack, out conflict)) return false;
            }
        }

        /// <summary>
        /// Propagación de restricciones: para cada celda que cambió, el vecino en la dirección d solo puede
        /// conservar los tiles que alguno de los tiles posibles de la celda admite en esa dirección.
        /// Las celdas fijas nunca se reducen.
        /// </summary>
        bool Propagate(bool[] editable, int W, int H, ulong[] dom, Stack<int> stack, out int conflict)
        {
            conflict = -1;
            while (stack.Count > 0)
            {
                int c = stack.Pop();
                int cx = c % W, cy = c / W;
                ulong dc = dom[c];
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + DX[d], ny = cy + DY[d];
                    if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                    int n = ny * W + nx;
                    if (!editable[n]) continue;

                    ulong support = 0;
                    ulong rest = dc;
                    while (rest != 0)
                    {
                        int a = LowestBit(rest);
                        rest &= rest - 1;
                        support |= allowed[d, a];
                    }

                    ulong nd = dom[n] & support;
                    if (nd == dom[n]) continue;
                    dom[n] = nd;
                    if (nd == 0)
                    {
                        conflict = n;
                        return false;
                    }
                    stack.Push(n);
                }
            }
            return true;
        }

        double Entropy(ulong mask)
        {
            double sum = 0, sumLog = 0;
            ulong rest = mask;
            while (rest != 0)
            {
                int t = LowestBit(rest);
                rest &= rest - 1;
                double w = weights[t];
                sum += w;
                sumLog += w * Math.Log(w);
            }
            return Math.Log(sum) - sumLog / sum;
        }

        int WeightedPick(ulong mask, Random rng)
        {
            double total = 0;
            ulong rest = mask;
            while (rest != 0)
            {
                int t = LowestBit(rest);
                rest &= rest - 1;
                total += weights[t];
            }
            double r = rng.NextDouble() * total;
            rest = mask;
            int last = 0;
            while (rest != 0)
            {
                int t = LowestBit(rest);
                rest &= rest - 1;
                last = t;
                r -= weights[t];
                if (r <= 0) return t;
            }
            return last;
        }

        static int LowestBit(ulong v)
        {
            if (v == 0) return -1;
            int n = 0;
            while ((v & 1UL) == 0)
            {
                v >>= 1;
                n++;
            }
            return n;
        }

        string StructuralMessage(MapGrid cur, bool[] editable, int cell)
        {
            int W = cur.width;
            int x = cell % W, y = cell / W;
            var sb = new StringBuilder();
            sb.Append($"Contradicción estructural en la celda ({x},{y}): ");

            var fixedNeighbours = new List<string>();
            for (int d = 0; d < 4; d++)
            {
                int nx = x + DX[d], ny = y + DY[d];
                if (!cur.InBounds(nx, ny))
                {
                    if (learnBorders) fixedNeighbours.Add("borde del mapa");
                    continue;
                }
                int n = ny * W + nx;
                if (editable[n]) continue;
                var def = tileSet.Get(cur.cells[n]);
                fixedNeighbours.Add($"({nx},{ny})={(def != null ? def.name : "?")}");
            }

            if (fixedNeighbours.Count > 0)
                sb.Append($"sus vecinos fijos [{string.Join(", ", fixedNeighbours)}] no admiten ningún tile en común según los ejemplos. ");
            else
                sb.Append("las restricciones propagadas desde las celdas fijas no dejan ningún tile posible. ");

            sb.Append("El mapa NO se modificó. Edita o desprotege alguna de esas celdas, o agranda la región.");
            return sb.ToString();
        }
    }
}
