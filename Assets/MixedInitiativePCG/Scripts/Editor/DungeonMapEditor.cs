using UnityEditor;
using UnityEngine;

namespace MixedInitiativePCG.EditorTools
{
    /// <summary>Inspector personalizado del mapa: resumen y acceso rápido a la herramienta.</summary>
    [CustomEditor(typeof(DungeonMap))]
    public class DungeonMapEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            var map = (DungeonMap)target;
            DrawDefaultInspector();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"Tamaño: {map.Width} × {map.Height}   ·   Celdas protegidas: {map.LockedCount()}");
            if (GUILayout.Button("Abrir herramienta de Iniciativa Mixta", GUILayout.Height(28)))
                MixedInitiativeWindow.Open();
            if (GUILayout.Button("Refrescar visuales"))
                map.RefreshVisuals(true);
        }
    }
}
