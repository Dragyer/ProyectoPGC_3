using UnityEngine;

namespace MixedInitiativePCG
{
    /// <summary>
    /// El CONTENIDO EDITABLE: vive en la escena y guarda la matriz de tiles y qué celdas están protegidas.
    /// Se serializa con la escena (persistente) y soporta Ctrl+Z porque el editor usa Undo.RecordObject.
    /// Los visuales (sprites o prefabs) se reconstruyen a partir de los datos y NO se guardan en la escena.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public class DungeonMap : MonoBehaviour
    {
        const string ContainerName = "__Tiles (generado)";

        public PCGConfig config;
        [Min(0.1f)] public float cellSize = 1f;

        [SerializeField, HideInInspector] int width = 32;
        [SerializeField, HideInInspector] int height = 20;
        [SerializeField, HideInInspector] int[] cells;
        [SerializeField, HideInInspector] bool[] locked;

        // --- Estado visual (no serializado) ---
        Transform container;
        GameObject[] visuals;
        int[] shownTiles;
        Object[] shownSources;
        MapGrid preview;
        static Sprite fallbackSprite;

        public int Width => width;
        public int Height => height;
        public int CellCount => width * height;
        public TileSet TileSet => config != null ? config.tileSet : null;
        public bool IsPreviewing => preview != null;

        // ------------------------------------------------------------------ datos

        public void EnsureData()
        {
            int n = width * height;
            if (cells == null || cells.Length != n)
            {
                cells = new int[n];
                int fill = DefaultFillIndex();
                for (int i = 0; i < n; i++) cells[i] = fill;
            }
            if (locked == null || locked.Length != n) locked = new bool[n];
        }

        public int DefaultFillIndex()
        {
            if (config == null || config.tileSet == null) return 0;
            int idx = config.tileSet.IndexOfSymbol(config.defaultFillSymbol);
            return idx >= 0 ? idx : 0;
        }

        public bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < width && y < height;
        public int Index(int x, int y) => y * width + x;

        public int GetCell(int x, int y) { EnsureData(); return cells[Index(x, y)]; }
        public void SetCell(int x, int y, int tile) { EnsureData(); cells[Index(x, y)] = tile; }
        public int GetCellAt(int index) { EnsureData(); return cells[index]; }
        public void SetCellAt(int index, int tile) { EnsureData(); cells[index] = tile; }

        public bool IsLocked(int x, int y) { EnsureData(); return locked[Index(x, y)]; }
        public bool IsLockedAt(int index) { EnsureData(); return locked[index]; }
        public void SetLocked(int x, int y, bool value) { EnsureData(); locked[Index(x, y)] = value; }

        public int LockedCount()
        {
            EnsureData();
            int n = 0;
            foreach (var l in locked) if (l) n++;
            return n;
        }

        public void UnlockAll()
        {
            EnsureData();
            for (int i = 0; i < locked.Length; i++) locked[i] = false;
        }

        /// <summary>Copia de los datos actuales (los generadores nunca tocan el mapa directamente).</summary>
        public MapGrid ToGrid()
        {
            EnsureData();
            var g = new MapGrid(width, height);
            System.Array.Copy(cells, g.cells, cells.Length);
            return g;
        }

        public void Initialize(int w, int h, int fill)
        {
            width = Mathf.Max(1, w);
            height = Mathf.Max(1, h);
            cells = new int[width * height];
            for (int i = 0; i < cells.Length; i++) cells[i] = fill;
            locked = new bool[width * height];
            preview = null;
            RefreshVisuals(true);
        }

        /// <summary>Cambia el tamaño conservando lo que ya existe (anclado arriba a la izquierda).</summary>
        public void Resize(int w, int h, int fill)
        {
            EnsureData();
            w = Mathf.Max(1, w);
            h = Mathf.Max(1, h);
            var newCells = new int[w * h];
            var newLocked = new bool[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    bool inside = x < width && y < height;
                    newCells[y * w + x] = inside ? cells[Index(x, y)] : fill;
                    newLocked[y * w + x] = inside && locked[Index(x, y)];
                }
            width = w;
            height = h;
            cells = newCells;
            locked = newLocked;
            preview = null;
            RefreshVisuals(true);
        }

        // ------------------------------------------------------------------ coordenadas

        /// <summary>Esquina inferior izquierda de la celda en coordenadas de mundo (la fila 0 queda arriba).</summary>
        public Vector3 CellCorner(int x, int y)
        {
            return transform.position + new Vector3(x * cellSize, (height - 1 - y) * cellSize, 0f);
        }

        public Vector3 CellCenter(int x, int y)
        {
            return CellCorner(x, y) + new Vector3(cellSize * 0.5f, cellSize * 0.5f, 0f);
        }

        /// <summary>Convierte un punto del mundo a celda. Devuelve false si cae fuera (x,y quedan igual calculados).</summary>
        public bool WorldToCell(Vector3 world, out int x, out int y)
        {
            Vector3 local = world - transform.position;
            x = Mathf.FloorToInt(local.x / cellSize);
            int row = Mathf.FloorToInt(local.y / cellSize);
            y = height - 1 - row;
            return InBounds(x, y);
        }

        public Bounds WorldBounds
        {
            get
            {
                var size = new Vector3(width * cellSize, height * cellSize, 0.1f);
                return new Bounds(transform.position + size * 0.5f, size);
            }
        }

        // ------------------------------------------------------------------ vista previa

        /// <summary>Muestra una propuesta en la escena SIN modificar los datos del mapa.</summary>
        public void ShowPreview(MapGrid grid)
        {
            preview = grid;
            RefreshVisuals();
        }

        public void ClearPreview()
        {
            if (preview == null) return;
            preview = null;
            RefreshVisuals();
        }

        // ------------------------------------------------------------------ visuales

        void OnEnable()
        {
            TileSet.Changed += OnAssetsChanged;
#if UNITY_EDITOR
            UnityEditor.Undo.undoRedoPerformed += OnUndoRedo;
#endif
            RefreshVisuals(true);
        }

        void OnDisable()
        {
            TileSet.Changed -= OnAssetsChanged;
#if UNITY_EDITOR
            UnityEditor.Undo.undoRedoPerformed -= OnUndoRedo;
#endif
            DestroyVisuals();
        }

        void OnValidate()
        {
#if UNITY_EDITOR
            // No se pueden crear/destruir objetos dentro de OnValidate: se difiere al siguiente tick del editor.
            UnityEditor.EditorApplication.delayCall += () => { if (this != null && isActiveAndEnabled) RefreshVisuals(true); };
#endif
        }

        void OnUndoRedo()
        {
            if (this != null && isActiveAndEnabled) RefreshVisuals();
        }

        void OnAssetsChanged()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall += () => { if (this != null && isActiveAndEnabled) RefreshVisuals(true); };
#else
            RefreshVisuals(true);
#endif
        }

        /// <summary>
        /// Sincroniza los objetos visuales con los datos (o con la vista previa). Solo reconstruye las celdas que cambiaron.
        /// </summary>
        public void RefreshVisuals(bool force = false)
        {
            EnsureData();
            int n = width * height;

            if (force || container == null || visuals == null || visuals.Length != n)
            {
                DestroyVisuals();
                var go = new GameObject(ContainerName);
                go.hideFlags = HideFlags.DontSave | HideFlags.NotEditable;
                go.transform.SetParent(transform, false);
                container = go.transform;
                visuals = new GameObject[n];
                shownTiles = new int[n];
                shownSources = new Object[n];
                for (int i = 0; i < n; i++) shownTiles[i] = int.MinValue;
#if UNITY_EDITOR
                UnityEditor.SceneVisibilityManager.instance.DisablePicking(go, true);
#endif
            }

            var set = TileSet;
            int[] data = (preview != null && preview.width == width && preview.height == height) ? preview.cells : cells;

            for (int i = 0; i < n; i++)
            {
                int t = data[i];
                var def = set != null ? set.Get(t) : null;
                Object source = def == null ? null : (def.prefab != null ? (Object)def.prefab : def.sprite);
                if (visuals[i] != null && shownTiles[i] == t && shownSources[i] == source) continue;
                BuildCell(i, t, def, source);
            }
        }

        void BuildCell(int i, int t, TileDefinition def, Object source)
        {
            int x = i % width, y = i / width;
            var localPos = new Vector3((x + 0.5f) * cellSize, (height - 1 - y + 0.5f) * cellSize, 0f);

            bool wantsPrefab = def != null && def.prefab != null;
            bool hadPrefab = shownSources[i] is GameObject;

            if (visuals[i] != null && (wantsPrefab || hadPrefab))
            {
                DestroySafe(visuals[i]);
                visuals[i] = null;
            }

            if (wantsPrefab)
            {
                var inst = Instantiate(def.prefab, container);
                inst.name = $"{def.name} ({x},{y})";
                inst.transform.localPosition = localPos;
                SetFlagsRecursive(inst.transform);
                visuals[i] = inst;
            }
            else
            {
                if (visuals[i] == null)
                {
                    var go = new GameObject($"cell ({x},{y})", typeof(SpriteRenderer));
                    go.hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy | HideFlags.NotEditable;
                    go.transform.SetParent(container, false);
                    visuals[i] = go;
                }

                var sr = visuals[i].GetComponent<SpriteRenderer>();
                var sprite = def != null && def.sprite != null ? def.sprite : FallbackSprite();
                sr.sprite = sprite;
                sr.color = def == null ? Color.magenta : (def.sprite != null ? Color.white : def.color);
                visuals[i].transform.localPosition = localPos;
                // Ajusta cualquier sprite (de cualquier tamaño o pixels-per-unit) al tamaño de la celda.
                var s = sprite.bounds.size;
                visuals[i].transform.localScale = new Vector3(
                    s.x > 0 ? cellSize / s.x : 1f,
                    s.y > 0 ? cellSize / s.y : 1f, 1f);
            }

            shownTiles[i] = t;
            shownSources[i] = source;
        }

        void DestroyVisuals()
        {
            if (container != null) DestroySafe(container.gameObject);
            // Por si quedó un contenedor huérfano (p. ej. tras recargar scripts).
            var orphan = transform.Find(ContainerName);
            while (orphan != null)
            {
                DestroySafe(orphan.gameObject);
                var next = transform.Find(ContainerName);
                if (next == orphan) break;
                orphan = next;
            }
            container = null;
            visuals = null;
        }

        static void SetFlagsRecursive(Transform t)
        {
            t.gameObject.hideFlags = HideFlags.DontSave | HideFlags.HideInHierarchy | HideFlags.NotEditable;
            foreach (Transform child in t) SetFlagsRecursive(child);
        }

        static void DestroySafe(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o);
            else DestroyImmediate(o);
        }

        static Sprite FallbackSprite()
        {
            if (fallbackSprite != null) return fallbackSprite;
            var tex = new Texture2D(4, 4) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            var px = new Color[16];
            for (int i = 0; i < px.Length; i++) px[i] = Color.white;
            tex.SetPixels(px);
            tex.Apply();
            fallbackSprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
            fallbackSprite.hideFlags = HideFlags.HideAndDontSave;
            return fallbackSprite;
        }
    }
}
