# Guía para la demostración y la defensa

## Guion de demostración (aprox. 8 minutos)

Cubre todo lo que exige la pauta.

1. **Representación (30 s):** abre `Examples/dungeon_01.txt` y explica la tabla de símbolos. Muestra `TileSet_Clasico` en el Inspector: símbolo, transitable, rol, generable y sprite.
2. **Mapa inicial (1 min):** en la ventana, elige el algoritmo **Ambos** y pulsa **Generar alternativas**. Muestra la lista ordenada y que la ★ es la mejor. Haz clic en una propuesta de WFC y en una de Markov y **compáralas**: WFC respeta mejor las puertas y los muros, y Markov hace manchas más orgánicas. Acepta la mejor.
3. **Ciclo 1, edición manual (1 min):** con **Pintar** coloca `E` y `S` (quedan protegidas en rojo). Muestra que la heurística *Recorrido* pasa de 0 a otro valor, o que sigue en 0 si no están conectadas.
4. **Ciclo 1, regeneración parcial (1 min):** con **Seleccionar** marca la zona entre `E` y `S`. Elige WFC y pulsa **Regenerar selección**. Muestra el recuadro amarillo, las celdas verdes, las rojas intactas y el mensaje "✔ Ninguna celda protegida…". Acepta.
5. **Ciclo 2, heurísticas guiando (1,5 min):** con la misma selección y Markov, pulsa **Refinar con heurísticas**. Muestra la curva de puntaje, la tabla antes/después y los minimapas. Acepta o rechaza explicando por qué: **el diseñador decide**.
6. **Contradicción (30 s):** protege celdas incompatibles y regenera una celda entre ellas con WFC. Aparece el mensaje de error, la celda en magenta y el mapa **no cambia**. También sirve la autoprueba: Tools ▸ PCG Mazmorras ▸ Ejecutar autoprueba.
7. **Recursos y ejemplos (1 min):** en `Config_Mazmorras`, cambia el TileSet a `TileSet_Hielo` y los visuales cambian. En el mapa, cambia la configuración a `Config_Cuevas` y genera: el estilo es de cuevas. **No se tocó código.**
8. Ctrl+Z para mostrar que toda acción es reversible.

## Cómo funciona cada parte (para explicarlo con tus palabras)

### El flujo de datos

```
DungeonMap (escena, serializado)
   │ ToGrid() + máscara editable (selección ∧ ¬protegida)
   ▼
GenerationRequest ──► WFCGenerator / MarkovGenerator ──► GenerationResult (copia nueva del mapa)
                                                         │
                                MapEvaluator.Evaluate ◄──┘
                                                         ▼
                                               Proposal (vista previa)
                                                         │ Aceptar
                                                         ▼
                      DungeonMap.SetCellAt solo donde la máscara es true (Undo.RecordObject)
```

**La clave de la "restricción fundamental":** los generadores **nunca tocan el mapa**. Reciben una copia y una máscara `editable[]`. Una celda con `editable == false` se trata como fija: en WFC su dominio es un solo tile, y en Markov solo se lee como contexto. Además, al aceptar se copian **solo** las celdas de la máscara. Así hay dos barreras.

### WFC, en 5 frases

1. **Aprendo adyacencias:** `allowed[d, a]` es una máscara de bits con los tiles que vi en la dirección `d` de `a` en los ejemplos.
2. Cada celda libre tiene un **dominio**, que es un `ulong` donde el bit *t* indica que el tile *t* todavía es posible.
3. **Observación:** elijo la celda libre con **menor entropía**, calculada con los pesos (frecuencias): `H = log(Σw) − Σ w·log w / Σw`.
4. **Selección:** colapso esa celda a un tile al azar ponderado por frecuencia. **Propagación:** a cada vecino le dejo solo los tiles admitidos por alguno de los tiles posibles de la celda (operación OR de las máscaras), y repito en cadena con una pila.
5. Si un dominio queda en 0 hay una **contradicción**. Si pasa al inicio es estructural y se informa; si no, se reinicia, hasta N intentos.

### Markov, en 4 frases

1. Recorro el mapa como un texto (fila por fila, de izquierda a derecha).
2. El **contexto** es izquierda + arriba (o una variante); fuera del mapa uso el símbolo **BORDE**.
3. `P(tile | contexto)` = conteo en los ejemplos / total. Si no conozco el contexto, uso uno más corto (**backoff**).
4. Con **lookahead**, en una región multiplico por la probabilidad de que el vecino fijo de la derecha o de abajo siga a ese tile, para que la región encaje.

### Heurísticas y optimización

- Todas las heurísticas usan **BFS / flood fill** con 4-vecindad sobre las celdas `walkable`.
- Se combinan con un promedio ponderado: `total = Σ(peso·valor) / Σ peso`.
- **Alternativas:** generar N → evaluar → ordenar → recomendar la primera.
- **Refinamiento (hill climbing):** elegir una ventana aleatoria de k×k dentro de la región → regenerarla → si `puntaje_nuevo > puntaje_mejor`, la acepto → repetir. Nunca empeora, pero puede quedarse en un óptimo local.

## Preguntas probables y respuestas

**¿Por qué WFC "simple tiled" y no el "overlapping model"?**
Con pocos ejemplos y 7 tiles, la adyacencia 1×1 basta y es fácil de explicar y depurar. El overlapping (patrones N×N) captura mejor la forma de las salas, pero necesita más ejemplos y contradice más seguido en regiones pequeñas.

**¿Por qué reiniciar ante una contradicción y no hacer backtracking?**
Las regiones son pequeñas (decenas o cientos de celdas), así que reiniciar es rápido. Además, distingo las contradicciones estructurales, que se informan sin reintentar porque nunca tendrían solución. El backtracking sería la mejora natural.

**¿Qué pasa si el diseñador pinta algo imposible?**
WFC lo detecta en la propagación inicial y dice qué celda y qué vecinos fijos causan el conflicto. El mapa no se modifica. Markov no falla: usa backoff y lo reporta en el mensaje.

**¿Cómo se tratan los bordes del mapa?**
En WFC, `edgeAllowed[d]` guarda qué tiles aparecieron en el borde en los ejemplos (opción *wfcLearnBorders*). En Markov, fuera del mapa está el símbolo BORDE, aprendido como cualquier otro.

**¿Por qué la entrada y la salida no las genera el algoritmo?**
Son decisiones de diseño (dónde empieza y termina el nivel) y deben ser únicas. Los algoritmos las dispersarían según su frecuencia. Al marcarlas como *no generables*, el diseñador las coloca y los algoritmos construyen alrededor. Esa es la iniciativa mixta.

**¿Qué limita a 64 tipos de tile?**
Los dominios de WFC son un `ulong` (64 bits) por rendimiento. Para tener más, se usaría `BitArray` o `bool[]`.

**¿Cómo se guarda el mapa?**
`DungeonMap` serializa `int[] cells` y `bool[] locked` con la escena. Los sprites se reconstruyen desde los datos y no se guardan (`HideFlags.DontSave`).

**¿Cómo funciona Ctrl+Z?**
Antes de cada cambio se llama a `Undo.RecordObject(map, ...)`. Al deshacer, Unity restaura los arreglos y `undoRedoPerformed` refresca los visuales.

**¿Cómo se interactúa con la escena?**
La ventana se suscribe a `SceneView.duringSceneGui`, que es el equivalente a `OnSceneGUI`. `HandleUtility.AddDefaultControl` evita que los clics seleccionen otros objetos. `HandleUtility.GUIPointToWorldRay` + `Plane.Raycast` convierten el mouse en una celda, y `Handles.DrawSolidRectangleWithOutline` dibuja las protecciones, la selección y los cambios.

**Una representación alternativa:** un grafo de salas y pasillos (los nodos son salas con tamaño y las aristas son conexiones), o meta-tiles 3×3 para WFC.

## Posibles modificaciones que podrían pedirte en vivo

- **Agregar una heurística:** añade un bloque en `MapEvaluator.Evaluate` (`eval.scores.Add(...)`) y un peso en `HeuristicSettings`. Por ejemplo: "enemigos no adyacentes a la entrada" o "cantidad de puertas".
- **Cambiar el contexto de Markov:** el campo *Markov Context* en el `PCGConfig`. No requiere código.
- **Cambiar el criterio del hill climbing para aceptar empates:** en `Optimizer.Refine`, cambia `e.total > bestEval.total + 1e-5f` por `>=`.
- **Agregar un tile nuevo** (por ejemplo, agua): agrégalo al TileSet, úsalo en un `.txt` de ejemplo y queda listo. No requiere código.
