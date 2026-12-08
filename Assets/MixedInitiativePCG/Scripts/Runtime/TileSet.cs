using System;
using System.Collections.Generic;
using UnityEngine;

namespace MixedInitiativePCG
{
    /// <summary>
    /// Rol semántico de un tile. Las heurísticas usan el rol (no el símbolo ni el nombre),
    /// así un TileSet distinto puede reutilizar las mismas heurísticas sin tocar código.
    /// </summary>
    public enum TileRole
    {
        Generic,
        Door,
        Entrance,
        Exit,
        Treasure,
        Enemy
    }

    /// <summary>
    /// Un elemento de la representación compartida. Cada celda del mapa guarda el ÍNDICE
    /// de una de estas definiciones dentro del TileSet.
    /// </summary>
    [Serializable]
    public class TileDefinition
    {
        public string name = "Tile";

        [Tooltip("Carácter que representa este tile en las matrices de entrenamiento (.txt).")]
        public string symbol = ".";

        [Tooltip("¿El jugador puede caminar sobre este tile? Lo usan las heurísticas de conectividad.")]
        public bool walkable = true;

        public TileRole role = TileRole.Generic;

        [Tooltip("Si es falso, WFC y Markov nunca colocan este tile por sí solos: queda reservado al diseñador " +
                 "(por ejemplo la entrada y la salida). Igual se aprende de los ejemplos para saber qué va a su alrededor.")]
        public bool generatable = true;

        [Tooltip("Color usado si no hay sprite asignado (y en las miniaturas de la ventana).")]
        public Color color = Color.white;

        [Tooltip("Recurso visual opcional. Si hay prefab, se usa el prefab; si no, el sprite; si no, un cuadrado del color.")]
        public Sprite sprite;

        public GameObject prefab;

        public char Symbol => string.IsNullOrEmpty(symbol) ? '\0' : symbol[0];
    }

    /// <summary>
    /// Conjunto de tiles (la "paleta" de la representación). Es un asset editable desde el Inspector:
    /// se pueden cambiar sprites/prefabs/símbolos sin modificar ningún script.
    /// </summary>
    [CreateAssetMenu(menuName = "Mixed Initiative PCG/Tile Set", fileName = "TileSet")]
    public class TileSet : ScriptableObject
    {
        /// <summary>Se dispara cuando se edita cualquier TileSet en el Inspector (para refrescar los visuales).</summary>
        public static event Action Changed;

        public List<TileDefinition> tiles = new List<TileDefinition>();

        public int Count => tiles.Count;

        public TileDefinition Get(int index)
        {
            return index >= 0 && index < tiles.Count ? tiles[index] : null;
        }

        public int IndexOfSymbol(char c)
        {
            for (int i = 0; i < tiles.Count; i++)
                if (tiles[i].Symbol == c) return i;
            return -1;
        }

        public int IndexOfSymbol(string s)
        {
            return string.IsNullOrEmpty(s) ? -1 : IndexOfSymbol(s[0]);
        }

        void OnValidate()
        {
            Changed?.Invoke();
        }

        public static void NotifyChanged()
        {
            Changed?.Invoke();
        }
    }
}
