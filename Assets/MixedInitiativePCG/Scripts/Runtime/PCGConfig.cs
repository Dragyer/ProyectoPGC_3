using System.Collections.Generic;
using UnityEngine;

namespace MixedInitiativePCG
{
    /// <summary>
    /// Configuración completa de la herramienta: qué TileSet usar, qué matrices de entrenamiento,
    /// y los parámetros de WFC, Markov y de las heurísticas. Se pueden tener varias (por ejemplo
    /// "Mazmorras" y "Cuevas") y cambiar entre ellas sin tocar código.
    /// </summary>
    [CreateAssetMenu(menuName = "Mixed Initiative PCG/Config", fileName = "PCGConfig")]
    public class PCGConfig : ScriptableObject
    {
        [Header("Representación")]
        public TileSet tileSet;

        [Tooltip("Matrices de entrenamiento: archivos .txt donde cada carácter es el símbolo de un tile del TileSet. " +
                 "Las líneas vacías y las que empiezan con // se ignoran.")]
        public List<TextAsset> trainingExamples = new List<TextAsset>();

        [Header("Mapa nuevo")]
        [Min(4)] public int defaultWidth = 32;
        [Min(4)] public int defaultHeight = 20;
        [Tooltip("Símbolo con el que se rellena un mapa vacío.")]
        public string defaultFillSymbol = "#";

        [Header("Wave Function Collapse")]
        [Tooltip("Si está activo, WFC aprende qué tiles pueden tocar el borde del mapa (en los ejemplos el borde siempre es muro).")]
        public bool wfcLearnBorders = true;
        [Tooltip("Estrategia ante contradicciones: reiniciar la región con otra secuencia aleatoria hasta este número de intentos.")]
        [Min(1)] public int wfcMaxAttempts = 30;

        [Header("Cadenas de Markov")]
        [Tooltip("Vecinos ya generados que forman el contexto (recorrido fila por fila, de izquierda a derecha y de arriba a abajo).")]
        public MarkovContext markovContext = MarkovContext.LeftUp;
        [Tooltip("Considera también los vecinos FIJOS de la derecha y de abajo al elegir un tile, para que la región encaje con el resto del mapa.")]
        public bool markovLookahead = true;
        [Tooltip("Suavizado de Laplace usado solo para las probabilidades de 'lookahead'.")]
        [Range(0.001f, 1f)] public float markovSmoothing = 0.05f;

        [Header("Heurísticas")]
        public HeuristicSettings heuristics = new HeuristicSettings();

        void OnValidate()
        {
            TileSet.NotifyChanged();
        }
    }
}
