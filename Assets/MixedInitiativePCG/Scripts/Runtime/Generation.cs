using System;
using System.Collections.Generic;
using UnityEngine;

namespace MixedInitiativePCG
{
    public enum Algorithm
    {
        WFC,
        Markov
    }

    /// <summary>
    /// Petición de generación. Siempre parte del mapa ACTUAL (con las ediciones del diseñador)
    /// y de una máscara que dice qué celdas se pueden cambiar. Todo lo demás es intocable.
    /// </summary>
    public class GenerationRequest
    {
        public MapGrid current;
        /// <summary>true = el generador puede cambiar esta celda (está en la región y no está protegida).</summary>
        public bool[] editable;
        public int seed;
    }

    public class GenerationResult
    {
        public bool success;
        public MapGrid grid;
        public string message;
        public string algorithm;
        public int attempts;
        /// <summary>Celdas donde se detectó el problema (se marcan en la escena).</summary>
        public List<Vector2Int> conflicts = new List<Vector2Int>();
    }

    public interface IMapGenerator
    {
        string Name { get; }
        void Train(IList<MapGrid> examples, TileSet tileSet);
        GenerationResult Generate(GenerationRequest request);
    }

    public static class GeneratorFactory
    {
        /// <summary>Crea y entrena un generador con los ejemplos actuales de la configuración.</summary>
        public static IMapGenerator Create(Algorithm algorithm, PCGConfig config, List<string> warnings)
        {
            if (config == null) throw new InvalidOperationException("No hay configuración (PCGConfig) asignada.");
            if (config.tileSet == null || config.tileSet.Count == 0)
                throw new InvalidOperationException("La configuración no tiene un TileSet con tiles.");

            var examples = TrainingParser.LoadExamples(config, warnings);
            if (examples.Count == 0)
                throw new InvalidOperationException("No hay matrices de entrenamiento válidas en la configuración.");

            IMapGenerator gen;
            if (algorithm == Algorithm.WFC)
                gen = new WFCGenerator(config.wfcLearnBorders, config.wfcMaxAttempts);
            else
                gen = new MarkovGenerator(config.markovContext, config.markovLookahead, config.markovSmoothing);

            gen.Train(examples, config.tileSet);
            return gen;
        }

        public static int CountEditable(bool[] editable)
        {
            int n = 0;
            foreach (var e in editable) if (e) n++;
            return n;
        }
    }
}
