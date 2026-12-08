using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace MixedInitiativePCG.EditorTools
{
    /// <summary>
    /// Ventana principal de la herramienta (Tools ▸ PCG Mazmorras ▸ Herramienta de Iniciativa Mixta).
    /// Controla el ciclo de co-creación: editar → seleccionar/proteger → pedir propuestas (WFC/Markov) →
    /// comparar con heurísticas → aceptar o rechazar → seguir editando.
    /// La interacción con la escena se hace en OnSceneGUI (suscrito a SceneView.duringSceneGui) usando Handles.
    /// </summary>
    public class MixedInitiativeWindow : EditorWindow
    {
        enum EditTool { Ninguna, Pintar, Proteger, Seleccionar }
        enum AlgoChoice { WFC, Markov, Ambos }

        static readonly string[] ToolNames = { "Ninguna", "Pintar", "Proteger", "Seleccionar" };

        // --- referencias ---
        DungeonMap map;

        // --- edición ---
        EditTool tool = EditTool.Ninguna;
        int paintTile = 1;
        bool lockOnPaint = true;
        bool hasSelection;
        RectInt selection;
        Vector2Int dragStart;
        int undoGroup = -1;
        Vector2Int hoverCell = new Vector2Int(-1, -1);

        // --- generación ---
        AlgoChoice algo = AlgoChoice.WFC;
        bool randomSeed = true;
        int seed = 12345;
        int alternativesPerAlgo = 4;
        int refineIterations = 60;
        int refineWindow = 5;
        int newWidth = 32, newHeight = 20;

        // --- propuestas ---
        readonly List<Proposal> proposals = new List<Proposal>();
        int selectedProposal = -1;
        bool[] proposalMask;
        bool showOriginal;

        // --- estado / mensajes ---
        string status = "Listo. Abre la Scene View para ver y editar el mapa.";
        MessageType statusType = MessageType.Info;
        readonly List<Vector2Int> conflictCells = new List<Vector2Int>();
        readonly List<string> trainingWarnings = new List<string>();
        Vector2 scroll;
        bool showWeights;

        [MenuItem("Tools/PCG Mazmorras/Herramienta de Iniciativa Mixta", priority = 0)]
        public static void Open()
        {
            var w = GetWindow<MixedInitiativeWindow>("Iniciativa Mixta");
            w.minSize = new Vector2(400, 500);
            w.Show();
        }

        // ================================================================== ciclo de vida

        void OnEnable()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            Undo.undoRedoPerformed += OnUndoRedo;
            FindMap();
        }

        void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            Undo.undoRedoPerformed -= OnUndoRedo;
            if (map != null) map.ClearPreview();
        }

        void OnSelectionChange()
        {
            var go = Selection.activeGameObject;
            if (go != null)
            {
                var m = go.GetComponentInParent<DungeonMap>();
                if (m != null && m != map) SetMap(m);
            }
        }

        void OnUndoRedo()
        {
            if (map != null) map.RefreshVisuals();
            Repaint();
            SceneView.RepaintAll();
        }

        void FindMap()
        {
            if (map == null) map = UnityEngine.Object.FindAnyObjectByType<DungeonMap>();
            if (map != null)
            {
                newWidth = map.Width;
                newHeight = map.Height;
            }
        }

        void SetMap(DungeonMap m)
        {
            if (map != null) map.ClearPreview();
            ClearProposals();
            map = m;
            hasSelection = false;
            FindMap();
            Repaint();
        }

        // ================================================================== GUI principal

        void OnGUI()
        {
            if (map == null) FindMap();
            scroll = EditorGUILayout.BeginScrollView(scroll);

            bool ready = DrawSetupSection();
            EditorGUILayout.HelpBox(status, statusType);

            if (ready)
            {
                DrawMapSection();
                DrawToolsSection();
                DrawSelectionSection();
                DrawGenerationSection();
                DrawProposalSection();
                DrawEvaluationSection();
            }

            EditorGUILayout.EndScrollView();
        }

        static void Header(string text)
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField(text, EditorStyles.boldLabel);
            var r = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(r, new Color(0.5f, 0.5f, 0.5f, 0.5f));
            EditorGUILayout.Space(2);
        }

        void SetStatus(string msg, MessageType type)
        {
            status = msg;
            statusType = type;
            Repaint();
        }

        // ------------------------------------------------------------------ 1. mapa y configuración

        bool DrawSetupSection()
        {
            Header("1 · Mapa y configuración");

            EditorGUI.BeginChangeCheck();
            var m = (DungeonMap)EditorGUILayout.ObjectField("Mapa en escena", map, typeof(DungeonMap), true);
            if (EditorGUI.EndChangeCheck()) SetMap(m);

            if (map == null)
            {
                EditorGUILayout.HelpBox("No hay un DungeonMap en la escena.", MessageType.Warning);
                if (GUILayout.Button("Crear mapa en la escena", GUILayout.Height(26))) CreateMapInScene();
                if (GUILayout.Button("Crear / actualizar assets de ejemplo")) ExampleAssetsCreator.CreateAll();
                return false;
            }

            EditorGUI.BeginChangeCheck();
            var cfg = (PCGConfig)EditorGUILayout.ObjectField("Configuración", map.config, typeof(PCGConfig), false);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(map, "Cambiar configuración");
                map.config = cfg;
                ClearProposals();
                map.RefreshVisuals(true);
                ValidateTraining();
            }

            if (map.config == null)
            {
                EditorGUILayout.HelpBox("Asigna un PCGConfig (TileSet + matrices de entrenamiento).", MessageType.Warning);
                if (GUILayout.Button("Crear / actualizar assets de ejemplo"))
                {
                    var created = ExampleAssetsCreator.CreateAll();
                    if (created != null)
                    {
                        Undo.RecordObject(map, "Asignar configuración");
                        map.config = created;
                        map.RefreshVisuals(true);
                    }
                }
                return false;
            }

            if (map.TileSet == null || map.TileSet.Count == 0)
            {
                EditorGUILayout.HelpBox("La configuración no tiene un TileSet con tiles.", MessageType.Warning);
                return false;
            }

            int exCount = 0;
            foreach (var t in map.config.trainingExamples) if (t != null) exCount++;
            EditorGUILayout.LabelField($"TileSet: {map.TileSet.name} ({map.TileSet.Count} tiles) · Ejemplos de entrenamiento: {exCount}");

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Editar configuración")) { Selection.activeObject = map.config; EditorGUIUtility.PingObject(map.config); }
                if (GUILayout.Button("Editar TileSet")) { Selection.activeObject = map.TileSet; EditorGUIUtility.PingObject(map.TileSet); }
                if (GUILayout.Button("Validar ejemplos")) ValidateTraining();
            }

            foreach (var w in trainingWarnings) EditorGUILayout.HelpBox(w, MessageType.Warning);
            return true;
        }

        void ValidateTraining()
        {
            trainingWarnings.Clear();
            if (map == null || map.config == null || map.TileSet == null) return;
            var examples = TrainingParser.LoadExamples(map.config, trainingWarnings);
            var sizes = new List<string>();
            int cells = 0;
            foreach (var e in examples)
            {
                sizes.Add($"{e.width}×{e.height}");
                cells += e.width * e.height;
            }
            SetStatus(examples.Count == 0
                    ? "No hay matrices de entrenamiento válidas."
                    : $"{examples.Count} matriz(ces) de entrenamiento válidas ({string.Join(", ", sizes)}; {cells} celdas en total).",
                examples.Count == 0 ? MessageType.Error : MessageType.Info);
        }

        void CreateMapInScene()
        {
            var go = new GameObject("Mapa Mazmorra (PCG)");
            Undo.RegisterCreatedObjectUndo(go, "Crear mapa");
            var m = go.AddComponent<DungeonMap>();
            m.config = FindDefaultConfig();
            int w = m.config != null ? m.config.defaultWidth : 32;
            int h = m.config != null ? m.config.defaultHeight : 20;
            m.Initialize(w, h, m.DefaultFillIndex());
            Selection.activeGameObject = go;
            SetMap(m);
            FrameMap();
            SetStatus("Mapa creado. Genera un mapa inicial en la sección 5.", MessageType.Info);
        }

        static PCGConfig FindDefaultConfig()
        {
            var guids = AssetDatabase.FindAssets("t:PCGConfig");
            if (guids.Length == 0) return ExampleAssetsCreator.CreateAll();
            foreach (var g in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(g);
                if (path.Contains("Mazmorra")) return AssetDatabase.LoadAssetAtPath<PCGConfig>(path);
            }
            return AssetDatabase.LoadAssetAtPath<PCGConfig>(AssetDatabase.GUIDToAssetPath(guids[0]));
        }

        // ------------------------------------------------------------------ 2. mapa

        void DrawMapSection()
        {
            Header("2 · Mapa");
            EditorGUILayout.LabelField($"Tamaño actual: {map.Width} × {map.Height} · Celdas protegidas: {map.LockedCount()}");
            using (new EditorGUILayout.HorizontalScope())
            {
                newWidth = Mathf.Clamp(EditorGUILayout.IntField("Ancho", newWidth), 4, 128);
                newHeight = Mathf.Clamp(EditorGUILayout.IntField("Alto", newHeight), 4, 128);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Redimensionar"))
                {
                    ClearProposals();
                    Undo.RecordObject(map, "Redimensionar mapa");
                    map.Resize(newWidth, newHeight, map.DefaultFillIndex());
                    hasSelection = false;
                    FrameMap();
                }
                if (GUILayout.Button("Vaciar") &&
                    EditorUtility.DisplayDialog("Vaciar mapa", "¿Rellenar todo el mapa con el tile por defecto y quitar todas las protecciones? (Se puede deshacer con Ctrl+Z)", "Vaciar", "Cancelar"))
                {
                    ClearProposals();
                    Undo.RecordObject(map, "Vaciar mapa");
                    map.Initialize(map.Width, map.Height, map.DefaultFillIndex());
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Desproteger todo"))
                {
                    Undo.RecordObject(map, "Desproteger todo");
                    map.UnlockAll();
                    SceneView.RepaintAll();
                }
                if (GUILayout.Button("Encuadrar en Scene View")) FrameMap();
                if (GUILayout.Button("Ajustar Main Camera")) FitMainCamera();
            }
        }

        void FrameMap()
        {
            var sv = SceneView.lastActiveSceneView;
            if (sv == null || map == null) return;
            sv.in2DMode = true;
            sv.Frame(map.WorldBounds, false);
        }

        void FitMainCamera()
        {
            var cam = Camera.main;
            if (cam == null || map == null)
            {
                SetStatus("No hay una cámara con el tag MainCamera.", MessageType.Warning);
                return;
            }
            Undo.RecordObject(cam, "Ajustar cámara");
            Undo.RecordObject(cam.transform, "Ajustar cámara");
            var b = map.WorldBounds;
            cam.orthographic = true;
            cam.transform.position = new Vector3(b.center.x, b.center.y, map.transform.position.z - 10f);
            cam.transform.rotation = Quaternion.identity;
            float aspect = cam.aspect > 0 ? cam.aspect : 16f / 9f;
            cam.orthographicSize = Mathf.Max(b.size.y * 0.5f, b.size.x * 0.5f / aspect) + 0.5f;
        }

        // ------------------------------------------------------------------ 3. herramientas de edición

        void DrawToolsSection()
        {
            Header("3 · Edición manual (en la Scene View)");
            tool = (EditTool)GUILayout.Toolbar((int)tool, ToolNames);

            if (proposals.Count > 0 && tool != EditTool.Ninguna)
                EditorGUILayout.HelpBox("Hay propuestas pendientes: acéptalas o recházalas antes de seguir editando.", MessageType.Info);

            switch (tool)
            {
                case EditTool.Ninguna:
                    EditorGUILayout.HelpBox("Elige una herramienta para trabajar sobre el mapa en la Scene View.", MessageType.None);
                    break;
                case EditTool.Pintar:
                    EditorGUILayout.HelpBox("Clic/arrastrar: pintar. Shift+clic: cuentagotas (tomar el tile de la celda).", MessageType.None);
                    lockOnPaint = EditorGUILayout.ToggleLeft("Fijar las celdas pintadas (quedan protegidas ante regeneraciones)", lockOnPaint);
                    DrawPalette();
                    break;
                case EditTool.Proteger:
                    EditorGUILayout.HelpBox("Clic/arrastrar: proteger celdas (rojo). Shift+arrastrar: desproteger.", MessageType.None);
                    break;
                case EditTool.Seleccionar:
                    EditorGUILayout.HelpBox("Arrastra un rectángulo en la Scene View para elegir la región a regenerar (amarillo).", MessageType.None);
                    break;
            }
        }

        void DrawPalette()
        {
            var set = map.TileSet;
            paintTile = Mathf.Clamp(paintTile, 0, set.Count - 1);
            const float bw = 96, bh = 40;
            int perRow = Mathf.Max(1, (int)((position.width - 30) / (bw + 4)));
            for (int i = 0; i < set.Count; i++)
            {
                if (i % perRow == 0) EditorGUILayout.BeginHorizontal();
                var r = GUILayoutUtility.GetRect(bw, bh, GUILayout.Width(bw), GUILayout.Height(bh));
                var def = set.tiles[i];
                if (GUI.Button(r, GUIContent.none)) paintTile = i;
                DrawTileSwatch(new Rect(r.x + 4, r.y + 4, 32, 32), def);
                GUI.Label(new Rect(r.x + 40, r.y + 3, r.width - 42, r.height - 6),
                    $"{def.name}\n'{def.symbol}'{(def.generatable ? "" : " · manual")}", EditorStyles.miniLabel);
                if (i == paintTile) DrawOutline(r, new Color(1f, 0.85f, 0.2f), 2);
                if (i % perRow == perRow - 1 || i == set.Count - 1) EditorGUILayout.EndHorizontal();
            }
        }

        static void DrawTileSwatch(Rect r, TileDefinition def)
        {
            if (def == null)
            {
                EditorGUI.DrawRect(r, Color.magenta);
                return;
            }
            if (def.sprite != null && def.sprite.texture != null)
            {
                var tex = def.sprite.texture;
                var tr = def.sprite.textureRect;
                GUI.DrawTextureWithTexCoords(r, tex, new Rect(tr.x / tex.width, tr.y / tex.height, tr.width / tex.width, tr.height / tex.height));
            }
            else EditorGUI.DrawRect(r, def.color);
        }

        static void DrawOutline(Rect r, Color c, float t)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, t), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - t, r.width, t), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, t, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        // ------------------------------------------------------------------ 4. selección y protección

        void DrawSelectionSection()
        {
            Header("4 · Región a regenerar y zonas protegidas");
            if (hasSelection)
            {
                ClampSelection();
                var mask = BuildEditableMask(true);
                int editable = GeneratorFactory.CountEditable(mask);
                int total = selection.width * selection.height;
                EditorGUILayout.LabelField($"Selección: x {selection.xMin}–{selection.xMax - 1}, y {selection.yMin}–{selection.yMax - 1} ({selection.width}×{selection.height})");
                EditorGUILayout.LabelField($"Modificables: {editable} celdas (verde) · Protegidas dentro: {total - editable} (rojo)");
            }
            else EditorGUILayout.LabelField("Sin selección: las regeneraciones afectan todo el mapa salvo lo protegido.");

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Seleccionar todo"))
                {
                    hasSelection = true;
                    selection = new RectInt(0, 0, map.Width, map.Height);
                    SceneView.RepaintAll();
                }
                if (GUILayout.Button("Quitar selección"))
                {
                    hasSelection = false;
                    SceneView.RepaintAll();
                }
            }
            using (new EditorGUI.DisabledScope(!hasSelection))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Proteger selección")) SetSelectionLocked(true);
                if (GUILayout.Button("Desproteger selección")) SetSelectionLocked(false);
            }
        }

        void ClampSelection()
        {
            int xMin = Mathf.Clamp(selection.xMin, 0, map.Width - 1);
            int yMin = Mathf.Clamp(selection.yMin, 0, map.Height - 1);
            int xMax = Mathf.Clamp(selection.xMax, xMin + 1, map.Width);
            int yMax = Mathf.Clamp(selection.yMax, yMin + 1, map.Height);
            selection = new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        void SetSelectionLocked(bool value)
        {
            Undo.RecordObject(map, value ? "Proteger selección" : "Desproteger selección");
            for (int y = selection.yMin; y < selection.yMax; y++)
                for (int x = selection.xMin; x < selection.xMax; x++)
                    map.SetLocked(x, y, value);
            SceneView.RepaintAll();
        }

        /// <summary>
        /// Máscara de celdas que un generador puede modificar: dentro de la selección (si se usa) y NO protegidas.
        /// Esta máscara es la que garantiza que nunca se sobrescriban las decisiones del diseñador.
        /// </summary>
        bool[] BuildEditableMask(bool useSelection)
        {
            int W = map.Width, H = map.Height;
            var mask = new bool[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    bool inRegion = !useSelection || !hasSelection || selection.Contains(new Vector2Int(x, y));
                    mask[y * W + x] = inRegion && !map.IsLocked(x, y);
                }
            return mask;
        }

        // ------------------------------------------------------------------ 5. generación

        void DrawGenerationSection()
        {
            Header("5 · Generación (el sistema propone)");
            algo = (AlgoChoice)EditorGUILayout.EnumPopup("Algoritmo", algo);
            using (new EditorGUILayout.HorizontalScope())
            {
                randomSeed = EditorGUILayout.ToggleLeft("Semilla aleatoria", randomSeed, GUILayout.Width(130));
                using (new EditorGUI.DisabledScope(randomSeed))
                    seed = EditorGUILayout.IntField(seed);
            }

            int scopeCells = GeneratorFactory.CountEditable(BuildEditableMask(true));
            EditorGUILayout.LabelField(hasSelection
                ? $"Ámbito: región seleccionada ({scopeCells} celdas modificables)"
                : $"Ámbito: mapa completo ({scopeCells} celdas modificables)", EditorStyles.miniLabel);

            using (new EditorGUI.DisabledScope(proposals.Count > 0))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent("Generar mapa completo", "Ignora la selección, pero respeta las celdas protegidas."), GUILayout.Height(24)))
                        RunSingle(false);
                    using (new EditorGUI.DisabledScope(!hasSelection))
                        if (GUILayout.Button(new GUIContent("Regenerar selección", "Solo cambia las celdas verdes de la región seleccionada."), GUILayout.Height(24)))
                            RunSingle(true);
                }

                EditorGUILayout.Space(4);
                alternativesPerAlgo = EditorGUILayout.IntSlider("Alternativas por algoritmo", alternativesPerAlgo, 2, 12);
                if (GUILayout.Button("Generar alternativas y ordenarlas por heurísticas", GUILayout.Height(24)))
                    RunAlternatives();

                EditorGUILayout.Space(4);
                refineIterations = EditorGUILayout.IntSlider("Iteraciones de refinamiento", refineIterations, 5, 300);
                refineWindow = EditorGUILayout.IntSlider("Tamaño de ventana", refineWindow, 2, 12);
                if (GUILayout.Button("Refinar con heurísticas (búsqueda local)", GUILayout.Height(24)))
                    RunRefine();
            }
        }

        int NextSeed()
        {
            if (randomSeed) seed = UnityEngine.Random.Range(1, int.MaxValue);
            return seed;
        }

        List<IMapGenerator> BuildGenerators()
        {
            trainingWarnings.Clear();
            var list = new List<IMapGenerator>();
            try
            {
                if (algo == AlgoChoice.WFC || algo == AlgoChoice.Ambos)
                    list.Add(GeneratorFactory.Create(Algorithm.WFC, map.config, trainingWarnings));
                if (algo == AlgoChoice.Markov || algo == AlgoChoice.Ambos)
                    list.Add(GeneratorFactory.Create(Algorithm.Markov, map.config, algo == AlgoChoice.Ambos ? null : trainingWarnings));
            }
            catch (Exception e)
            {
                SetStatus(e.Message, MessageType.Error);
                return null;
            }
            return list;
        }

        Evaluation Evaluate(MapGrid g) => MapEvaluator.Evaluate(g, map.TileSet, map.config.heuristics);

        bool PrepareRun(bool useSelection, out bool[] mask, out List<IMapGenerator> gens)
        {
            gens = null;
            conflictCells.Clear();
            mask = BuildEditableMask(useSelection);
            if (GeneratorFactory.CountEditable(mask) == 0)
            {
                SetStatus("No hay celdas modificables: todo el ámbito está protegido. No se generó nada.", MessageType.Warning);
                SceneView.RepaintAll();
                return false;
            }
            gens = BuildGenerators();
            return gens != null;
        }

        void RunSingle(bool useSelection)
        {
            if (!PrepareRun(useSelection, out var mask, out var gens)) return;
            var current = map.ToGrid();
            int s = NextSeed();
            var results = new List<Proposal>();
            var messages = new List<string>();
            bool anyFail = false;

            foreach (var gen in gens)
            {
                var r = gen.Generate(new GenerationRequest { current = current, editable = mask, seed = s });
                messages.Add($"[{gen.Name}] {r.message}");
                if (!r.success)
                {
                    anyFail = true;
                    conflictCells.AddRange(r.conflicts);
                    continue;
                }
                results.Add(new Proposal
                {
                    label = $"{gen.Name} · semilla {s}",
                    algorithm = gen.Name,
                    seed = s,
                    grid = r.grid,
                    evaluation = Evaluate(r.grid),
                    changedCells = r.grid.CountDifferences(current),
                    message = r.message
                });
            }

            SetProposals(results, mask);
            SetStatus(string.Join("\n", messages) + (results.Count > 0 ? "\nRevisa la propuesta en la sección 6." : ""),
                anyFail ? (results.Count > 0 ? MessageType.Warning : MessageType.Error) : MessageType.Info);
        }

        void RunAlternatives()
        {
            if (!PrepareRun(true, out var mask, out var gens)) return;
            var current = map.ToGrid();
            var failures = new List<GenerationResult>();
            int s = NextSeed();
            var list = Optimizer.Alternatives(gens, current, mask, alternativesPerAlgo, s, Evaluate, failures);
            foreach (var f in failures) conflictCells.AddRange(f.conflicts);
            SetProposals(list, mask);

            string msg = $"{list.Count} alternativa(s) generadas y ordenadas por puntaje heurístico (la ★ es la recomendada).";
            if (failures.Count > 0) msg += $"\n{failures.Count} intento(s) fallaron: {failures[0].message}";
            SetStatus(msg, list.Count == 0 ? MessageType.Error : (failures.Count > 0 ? MessageType.Warning : MessageType.Info));
        }

        void RunRefine()
        {
            if (!PrepareRun(true, out var mask, out var gens)) return;
            var current = map.ToGrid();
            int s = NextSeed();
            var p = Optimizer.Refine(gens, current, mask, refineIterations, refineWindow, s, Evaluate, out int improvements, out int failures);
            if (improvements == 0)
            {
                SetProposals(new List<Proposal>(), mask);
                SetStatus($"El refinamiento no encontró ninguna mejora en {refineIterations} iteraciones ({failures} fallidas). El mapa se mantiene. " +
                          "Prueba más iteraciones, otra semilla o una región más grande.", MessageType.Warning);
                return;
            }
            SetProposals(new List<Proposal> { p }, mask);
            SetStatus(p.message + "\nCompara antes/después en la sección 6 y decide.", MessageType.Info);
        }

        // ------------------------------------------------------------------ 6. propuestas

        void SetProposals(List<Proposal> list, bool[] mask)
        {
            proposals.Clear();
            proposals.AddRange(list);
            proposalMask = mask;
            selectedProposal = proposals.Count > 0 ? 0 : -1;
            showOriginal = false;
            UpdatePreview();
        }

        void ClearProposals()
        {
            proposals.Clear();
            selectedProposal = -1;
            proposalMask = null;
            if (map != null) map.ClearPreview();
            SceneView.RepaintAll();
        }

        void UpdatePreview()
        {
            if (map == null) return;
            if (selectedProposal >= 0 && selectedProposal < proposals.Count && !showOriginal)
                map.ShowPreview(proposals[selectedProposal].grid);
            else
                map.ClearPreview();
            SceneView.RepaintAll();
            Repaint();
        }

        void DrawProposalSection()
        {
            Header("6 · Propuestas (el diseñador decide)");
            if (proposals.Count == 0)
            {
                EditorGUILayout.LabelField("No hay propuestas pendientes.", EditorStyles.miniLabel);
                return;
            }

            var current = map.ToGrid();
            var currentEval = Evaluate(current);

            EditorGUILayout.HelpBox("La escena muestra la propuesta como VISTA PREVIA (celdas cambiadas en celeste). " +
                                    "El mapa real no cambia hasta que aceptes.", MessageType.None);

            for (int i = 0; i < proposals.Count; i++)
            {
                var p = proposals[i];
                float delta = (p.evaluation.total - currentEval.total) * 100f;
                string text = $"{(i == 0 && proposals.Count > 1 ? "★ " : "")}#{i + 1}  {p.label}\n" +
                              $"Puntaje {p.evaluation.total * 100f:0.0} ({delta:+0.0;-0.0;±0}) · {p.changedCells} celdas cambian";
                var style = new GUIStyle(EditorStyles.helpBox) { fontSize = 11, richText = false };
                var bg = GUI.backgroundColor;
                if (i == selectedProposal) GUI.backgroundColor = new Color(0.55f, 0.85f, 1f);
                if (GUILayout.Button(text, style))
                {
                    selectedProposal = i;
                    UpdatePreview();
                }
                GUI.backgroundColor = bg;
            }

            if (selectedProposal < 0) return;
            var sel = proposals[selectedProposal];

            EditorGUI.BeginChangeCheck();
            showOriginal = EditorGUILayout.ToggleLeft("Mostrar el mapa ORIGINAL en la escena (para comparar)", showOriginal);
            if (EditorGUI.EndChangeCheck()) UpdatePreview();

            // Comparación visual lado a lado.
            DrawSideBySide(current, sel.grid);

            // Tabla de heurísticas antes / después.
            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Heurística", EditorStyles.boldLabel, GUILayout.MinWidth(150));
                EditorGUILayout.LabelField("Actual", EditorStyles.boldLabel, GUILayout.Width(55));
                EditorGUILayout.LabelField("Propuesta", EditorStyles.boldLabel, GUILayout.Width(70));
                EditorGUILayout.LabelField("Δ", EditorStyles.boldLabel, GUILayout.Width(45));
            }
            for (int i = 0; i < sel.evaluation.scores.Count; i++)
            {
                var a = currentEval.scores[i];
                var b = sel.evaluation.scores[i];
                DeltaRow($"{b.name} (peso {b.weight:0.##})", a.value, b.value);
                EditorGUILayout.LabelField("    " + b.detail, EditorStyles.miniLabel);
            }
            DeltaRow("TOTAL", currentEval.total, sel.evaluation.total, true);

            // Verificación de la restricción fundamental.
            int violated = 0;
            if (proposalMask != null && proposalMask.Length == current.Count)
                for (int i = 0; i < current.Count; i++)
                    if (!proposalMask[i] && sel.grid.cells[i] != current.cells[i]) violated++;
            EditorGUILayout.HelpBox(violated == 0
                    ? "✔ Ninguna celda protegida ni fuera de la región cambia en esta propuesta."
                    : $"✖ {violated} celdas protegidas difieren (el mapa cambió después de generar: al aceptar se ignorarán).",
                violated == 0 ? MessageType.None : MessageType.Warning);

            if (sel.history != null && sel.history.Count > 1) DrawHistory(sel.history);

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                var bg = GUI.backgroundColor;
                GUI.backgroundColor = new Color(0.5f, 1f, 0.5f);
                if (GUILayout.Button($"Aceptar #{selectedProposal + 1}", GUILayout.Height(30))) AcceptSelected();
                GUI.backgroundColor = new Color(1f, 0.6f, 0.6f);
                if (GUILayout.Button("Rechazar todas", GUILayout.Height(30)))
                {
                    ClearProposals();
                    SetStatus("Propuestas rechazadas. El mapa no cambió.", MessageType.Info);
                }
                GUI.backgroundColor = bg;
            }
        }

        static void DeltaRow(string label, float before, float after, bool bold = false)
        {
            var style = bold ? EditorStyles.boldLabel : EditorStyles.label;
            float d = (after - before) * 100f;
            var deltaStyle = new GUIStyle(style);
            deltaStyle.normal.textColor = d > 0.05f ? new Color(0.2f, 0.75f, 0.3f) : (d < -0.05f ? new Color(0.9f, 0.3f, 0.3f) : style.normal.textColor);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(label, style, GUILayout.MinWidth(150));
                EditorGUILayout.LabelField($"{before * 100f:0.0}", style, GUILayout.Width(55));
                EditorGUILayout.LabelField($"{after * 100f:0.0}", style, GUILayout.Width(70));
                EditorGUILayout.LabelField($"{d:+0.0;-0.0;0}", deltaStyle, GUILayout.Width(45));
            }
        }

        void AcceptSelected()
        {
            var p = proposals[selectedProposal];
            Undo.RecordObject(map, "Aceptar propuesta PCG");
            int changed = 0;
            // Solo se copian las celdas que la máscara permitía: las protegidas quedan intactas sí o sí.
            for (int i = 0; i < map.CellCount; i++)
            {
                if (proposalMask != null && !proposalMask[i]) continue;
                if (map.GetCellAt(i) != p.grid.cells[i]) changed++;
                map.SetCellAt(i, p.grid.cells[i]);
            }
            EditorUtility.SetDirty(map);
            ClearProposals();
            map.RefreshVisuals();
            SetStatus($"Propuesta aceptada ({changed} celdas cambiaron). Puedes seguir editando o pedir otra propuesta (Ctrl+Z deshace).", MessageType.Info);
        }

        void DrawSideBySide(MapGrid before, MapGrid after)
        {
            float avail = position.width - 40;
            float cell = Mathf.Clamp(Mathf.Floor((avail / 2f - 8) / before.width), 2, 10);
            float w = cell * before.width, h = cell * before.height;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Actual", EditorStyles.centeredGreyMiniLabel, GUILayout.Width(w));
                GUILayout.Space(8);
                EditorGUILayout.LabelField("Propuesta", EditorStyles.centeredGreyMiniLabel, GUILayout.Width(w));
            }
            var r = GUILayoutUtility.GetRect(w * 2 + 8, h, GUILayout.ExpandWidth(false));
            if (Event.current.type != EventType.Repaint) return;
            DrawMiniMap(new Rect(r.x, r.y, w, h), before, null, cell);
            DrawMiniMap(new Rect(r.x + w + 8, r.y, w, h), after, before, cell);
        }

        void DrawMiniMap(Rect r, MapGrid g, MapGrid compare, float cell)
        {
            var set = map.TileSet;
            for (int y = 0; y < g.height; y++)
                for (int x = 0; x < g.width; x++)
                {
                    var cr = new Rect(r.x + x * cell, r.y + y * cell, cell, cell);
                    DrawTileSwatch(cr, set.Get(g[x, y]));
                    if (compare != null && compare[x, y] != g[x, y])
                        DrawOutline(cr, new Color(0.2f, 0.9f, 1f), 1);
                    else if (compare == null && map.IsLocked(x, y))
                        EditorGUI.DrawRect(cr, new Color(1f, 0.1f, 0.1f, 0.35f));
                }
        }

        static void DrawHistory(List<float> history)
        {
            EditorGUILayout.LabelField("Evolución del puntaje durante el refinamiento", EditorStyles.miniBoldLabel);
            var r = GUILayoutUtility.GetRect(200, 70, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.2f));
            float min = float.MaxValue, max = float.MinValue;
            foreach (var v in history) { min = Mathf.Min(min, v); max = Mathf.Max(max, v); }
            if (max - min < 0.01f) { max += 0.005f; min -= 0.005f; }
            var pts = new Vector3[history.Count];
            for (int i = 0; i < history.Count; i++)
            {
                float t = (float)i / (history.Count - 1);
                float v = (history[i] - min) / (max - min);
                pts[i] = new Vector3(r.x + 4 + t * (r.width - 8), r.yMax - 4 - v * (r.height - 8), 0);
            }
            Handles.color = new Color(0.3f, 0.9f, 0.4f);
            Handles.DrawAAPolyLine(2f, pts);
            GUI.Label(new Rect(r.x + 4, r.y + 2, 200, 16), $"{max * 100f:0.0}", EditorStyles.miniLabel);
            GUI.Label(new Rect(r.x + 4, r.yMax - 16, 200, 16), $"{min * 100f:0.0}", EditorStyles.miniLabel);
        }

        // ------------------------------------------------------------------ 7. evaluación

        void DrawEvaluationSection()
        {
            Header("7 · Evaluación del mapa actual");
            var eval = Evaluate(map.ToGrid());
            foreach (var s in eval.scores)
            {
                var r = EditorGUILayout.GetControlRect(false, 18);
                EditorGUI.ProgressBar(r, s.value, $"{s.name}: {s.value * 100f:0}  (peso {s.weight:0.##})");
                EditorGUILayout.LabelField("    " + s.detail, EditorStyles.miniLabel);
            }
            var tr = EditorGUILayout.GetControlRect(false, 22);
            EditorGUI.ProgressBar(tr, eval.total, $"PUNTAJE TOTAL: {eval.total * 100f:0.0} / 100");

            showWeights = EditorGUILayout.Foldout(showWeights, "Pesos y parámetros de las heurísticas", true);
            if (showWeights)
            {
                var hs = map.config.heuristics;
                EditorGUI.BeginChangeCheck();
                float c = EditorGUILayout.Slider("Peso conectividad", hs.connectivityWeight, 0, 1);
                float p = EditorGUILayout.Slider("Peso recorrido E→S", hs.pathWeight, 0, 1);
                float f = EditorGUILayout.Slider("Peso proporción de suelo", hs.floorRatioWeight, 0, 1);
                float ct = EditorGUILayout.Slider("Peso accesibilidad contenido", hs.contentWeight, 0, 1);
                float mn = hs.minFloorRatio, mx = hs.maxFloorRatio;
                EditorGUILayout.MinMaxSlider($"Suelo deseado ({mn * 100f:0}–{mx * 100f:0}%)", ref mn, ref mx, 0f, 1f);
                float tp = EditorGUILayout.Slider("Largo de camino objetivo", hs.targetPathFraction, 0.1f, 2f);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(map.config, "Cambiar pesos de heurísticas");
                    hs.connectivityWeight = c;
                    hs.pathWeight = p;
                    hs.floorRatioWeight = f;
                    hs.contentWeight = ct;
                    hs.minFloorRatio = mn;
                    hs.maxFloorRatio = mx;
                    hs.targetPathFraction = tp;
                    EditorUtility.SetDirty(map.config);
                    // Re-evaluar las propuestas pendientes con los nuevos pesos.
                    foreach (var prop in proposals) prop.evaluation = Evaluate(prop.grid);
                }
            }
        }

        // ================================================================== Scene View

        void OnSceneGUI(SceneView sv)
        {
            if (map == null || map.TileSet == null) return;
            var e = Event.current;
            if (e.type == EventType.Repaint) DrawOverlays();
            HandleInput(e);
        }

        Vector3[] CellQuad(int x, int y, int w = 1, int h = 1)
        {
            float cs = map.cellSize;
            var bl = map.CellCorner(x, y + h - 1);
            return new[]
            {
                bl,
                bl + new Vector3(0, h * cs, 0),
                bl + new Vector3(w * cs, h * cs, 0),
                bl + new Vector3(w * cs, 0, 0)
            };
        }

        void DrawOverlays()
        {
            int W = map.Width, H = map.Height;

            // Borde del mapa.
            Handles.DrawSolidRectangleWithOutline(CellQuad(0, 0, W, H), Color.clear, new Color(1, 1, 1, 0.6f));

            // Celdas protegidas (rojo) y celdas modificables de la selección (verde).
            var lockFill = new Color(1f, 0.15f, 0.15f, 0.28f);
            var lockLine = new Color(1f, 0.2f, 0.2f, 0.85f);
            var editFill = new Color(0.2f, 1f, 0.3f, 0.12f);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    if (map.IsLocked(x, y))
                    {
                        var q = CellQuad(x, y);
                        Handles.DrawSolidRectangleWithOutline(q, lockFill, lockLine);
                        Handles.color = lockLine;
                        Handles.DrawLine(q[0], q[2]);
                    }
                    else if (hasSelection && selection.Contains(new Vector2Int(x, y)))
                        Handles.DrawSolidRectangleWithOutline(CellQuad(x, y), editFill, Color.clear);
                }

            if (hasSelection)
                Handles.DrawSolidRectangleWithOutline(CellQuad(selection.x, selection.y, selection.width, selection.height),
                    Color.clear, new Color(1f, 0.9f, 0.1f, 1f));

            // Celdas que cambian en la propuesta mostrada.
            if (selectedProposal >= 0 && selectedProposal < proposals.Count)
            {
                var g = proposals[selectedProposal].grid;
                if (g.width == W && g.height == H)
                    for (int y = 0; y < H; y++)
                        for (int x = 0; x < W; x++)
                            if (g[x, y] != map.GetCell(x, y))
                                Handles.DrawSolidRectangleWithOutline(CellQuad(x, y), new Color(0.2f, 0.9f, 1f, 0.15f), new Color(0.2f, 0.9f, 1f, 1f));
            }

            // Celdas donde falló la generación.
            foreach (var c in conflictCells)
                if (map.InBounds(c.x, c.y))
                    Handles.DrawSolidRectangleWithOutline(CellQuad(c.x, c.y), new Color(1f, 0f, 1f, 0.5f), Color.magenta);

            // Celda bajo el cursor.
            if (tool != EditTool.Ninguna && map.InBounds(hoverCell.x, hoverCell.y))
            {
                Handles.DrawSolidRectangleWithOutline(CellQuad(hoverCell.x, hoverCell.y), new Color(1, 1, 1, 0.15f), Color.white);
                var def = map.TileSet.Get(map.GetCell(hoverCell.x, hoverCell.y));
                Handles.Label(map.CellCenter(hoverCell.x, hoverCell.y) + new Vector3(0.6f, 0.6f, 0) * map.cellSize,
                    $"({hoverCell.x},{hoverCell.y}) {(def != null ? def.name : "?")}{(map.IsLocked(hoverCell.x, hoverCell.y) ? " [protegida]" : "")}",
                    EditorStyles.whiteBoldLabel);
            }

            Handles.BeginGUI();
            string info = tool == EditTool.Pintar ? $"Pintar: {map.TileSet.Get(paintTile)?.name}"
                : tool == EditTool.Proteger ? "Proteger (Shift = desproteger)"
                : tool == EditTool.Seleccionar ? "Seleccionar región" : "Sin herramienta";
            if (proposals.Count > 0) info += showOriginal ? " · viendo ORIGINAL" : " · viendo PROPUESTA";
            GUI.Label(new Rect(10, 10, 420, 22), "PCG Iniciativa Mixta — " + info, EditorStyles.whiteLargeLabel);
            Handles.EndGUI();
        }

        bool MouseCell(Vector2 mousePos, out int x, out int y)
        {
            x = y = -1;
            var ray = HandleUtility.GUIPointToWorldRay(mousePos);
            var plane = new Plane(Vector3.forward, map.transform.position);
            if (!plane.Raycast(ray, out float d)) return false;
            return map.WorldToCell(ray.GetPoint(d), out x, out y);
        }

        void HandleInput(Event e)
        {
            if (tool == EditTool.Ninguna) return;

            int id = GUIUtility.GetControlID(FocusType.Passive);
            if (e.type == EventType.Layout)
            {
                HandleUtility.AddDefaultControl(id); // evita que los clics seleccionen otros objetos
                return;
            }
            if (e.alt) return; // Alt deja navegar la cámara

            bool inside = MouseCell(e.mousePosition, out int x, out int y);
            if (e.type == EventType.MouseMove)
            {
                var hc = inside ? new Vector2Int(x, y) : new Vector2Int(-1, -1);
                if (hc != hoverCell)
                {
                    hoverCell = hc;
                    SceneView.RepaintAll();
                }
                return;
            }

            switch (e.type)
            {
                case EventType.MouseDown:
                    if (e.button != 0) break;
                    if (proposals.Count > 0)
                    {
                        SetStatus("Acepta o rechaza las propuestas pendientes antes de seguir editando.", MessageType.Warning);
                        e.Use();
                        break;
                    }
                    GUIUtility.hotControl = id;
                    Undo.IncrementCurrentGroup();
                    undoGroup = Undo.GetCurrentGroup();
                    if (tool == EditTool.Seleccionar)
                    {
                        x = Mathf.Clamp(x, 0, map.Width - 1);
                        y = Mathf.Clamp(y, 0, map.Height - 1);
                        dragStart = new Vector2Int(x, y);
                        selection = new RectInt(x, y, 1, 1);
                        hasSelection = true;
                    }
                    else if (inside) ApplyBrush(x, y, e.shift);
                    e.Use();
                    Repaint();
                    break;

                case EventType.MouseDrag:
                    if (GUIUtility.hotControl != id) break;
                    if (tool == EditTool.Seleccionar)
                    {
                        x = Mathf.Clamp(x, 0, map.Width - 1);
                        y = Mathf.Clamp(y, 0, map.Height - 1);
                        int x0 = Mathf.Min(x, dragStart.x), y0 = Mathf.Min(y, dragStart.y);
                        selection = new RectInt(x0, y0, Mathf.Abs(x - dragStart.x) + 1, Mathf.Abs(y - dragStart.y) + 1);
                    }
                    else if (inside) ApplyBrush(x, y, e.shift);
                    hoverCell = inside ? new Vector2Int(x, y) : new Vector2Int(-1, -1);
                    e.Use();
                    Repaint();
                    SceneView.RepaintAll();
                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl != id) break;
                    GUIUtility.hotControl = 0;
                    if (undoGroup >= 0) Undo.CollapseUndoOperations(undoGroup);
                    undoGroup = -1;
                    e.Use();
                    Repaint();
                    break;
            }
        }

        void ApplyBrush(int x, int y, bool shift)
        {
            if (tool == EditTool.Pintar)
            {
                if (shift)
                {
                    paintTile = map.GetCell(x, y); // cuentagotas
                    Repaint();
                    return;
                }
                if (map.GetCell(x, y) == paintTile && (!lockOnPaint || map.IsLocked(x, y))) return;
                Undo.RecordObject(map, "Pintar celda");
                map.SetCell(x, y, paintTile);
                if (lockOnPaint) map.SetLocked(x, y, true);
                map.RefreshVisuals();
                conflictCells.Clear();
            }
            else if (tool == EditTool.Proteger)
            {
                bool value = !shift;
                if (map.IsLocked(x, y) == value) return;
                Undo.RecordObject(map, value ? "Proteger celda" : "Desproteger celda");
                map.SetLocked(x, y, value);
            }
            SceneView.RepaintAll();
        }
    }
}
