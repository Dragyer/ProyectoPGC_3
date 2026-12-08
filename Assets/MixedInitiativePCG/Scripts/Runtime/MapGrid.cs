using System;
using System.Collections.Generic;
using UnityEngine;

namespace MixedInitiativePCG
{
    /// <summary>
    /// REPRESENTACIÓN COMPARTIDA: una matriz de enteros. Cada celda guarda el índice de un tile del TileSet
    /// (-1 = desconocido, solo puede aparecer en ejemplos con símbolos no reconocidos).
    /// Coordenadas: x = columna (0 a la izquierda), y = fila (0 ARRIBA), igual que se lee un archivo de texto.
    /// WFC, Markov, las heurísticas y el editor trabajan sobre esta misma clase.
    /// </summary>
    [Serializable]
    public class MapGrid
    {
        public int width;
        public int height;
        public int[] cells;

        public MapGrid(int width, int height, int fill = 0)
        {
            this.width = width;
            this.height = height;
            cells = new int[width * height];
            for (int i = 0; i < cells.Length; i++) cells[i] = fill;
        }

        public int this[int x, int y]
        {
            get => cells[y * width + x];
            set => cells[y * width + x] = value;
        }

        public int Count => cells.Length;

        public int Index(int x, int y) => y * width + x;

        public bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < width && y < height;

        public MapGrid Clone()
        {
            var g = new MapGrid(width, height);
            Array.Copy(cells, g.cells, cells.Length);
            return g;
        }

        public int CountDifferences(MapGrid other)
        {
            if (other == null || other.cells.Length != cells.Length) return -1;
            int n = 0;
            for (int i = 0; i < cells.Length; i++)
                if (cells[i] != other.cells[i]) n++;
            return n;
        }

        public Vector2Int CellOf(int index) => new Vector2Int(index % width, index / width);
    }

    /// <summary>
    /// Convierte las matrices de entrenamiento (TextAsset) en MapGrid usando los símbolos del TileSet.
    /// </summary>
    public static class TrainingParser
    {
        public static MapGrid Parse(string text, TileSet set, string sourceName, List<string> warnings)
        {
            var lines = new List<string>();
            foreach (var raw in text.Replace("\r", "").Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.Length == 0 || line.StartsWith("//")) continue;
                lines.Add(line);
            }

            if (lines.Count == 0)
            {
                warnings?.Add($"'{sourceName}' está vacío.");
                return null;
            }

            int w = 0;
            foreach (var l in lines) w = Mathf.Max(w, l.Length);
            bool ragged = false;
            var unknown = new HashSet<char>();
            var grid = new MapGrid(w, lines.Count, -1);

            for (int y = 0; y < lines.Count; y++)
            {
                if (lines[y].Length != w) ragged = true;
                for (int x = 0; x < lines[y].Length; x++)
                {
                    int t = set.IndexOfSymbol(lines[y][x]);
                    if (t < 0) unknown.Add(lines[y][x]);
                    grid[x, y] = t;
                }
            }

            if (ragged)
                warnings?.Add($"'{sourceName}': las filas tienen distinto largo; lo que falta se trata como desconocido.");
            if (unknown.Count > 0)
                warnings?.Add($"'{sourceName}': símbolos sin tile asignado ({string.Join(" ", unknown)}); se ignoran al aprender.");
            return grid;
        }

        public static List<MapGrid> LoadExamples(PCGConfig config, List<string> warnings)
        {
            var result = new List<MapGrid>();
            if (config == null || config.tileSet == null) return result;
            foreach (var asset in config.trainingExamples)
            {
                if (asset == null) continue;
                var g = Parse(asset.text, config.tileSet, asset.name, warnings);
                if (g != null) result.Add(g);
            }
            return result;
        }
    }
}
