# Mazmorras de Iniciativa Mixta — WFC + Cadenas de Markov en Unity

Herramienta para el **editor de Unity** que permite a un diseñador **co-crear mazmorras 2D** junto a dos algoritmos de generación procedural: **Wave Function Collapse (WFC)** y **cadenas de Markov**. El diseñador pinta, protege zonas y pide propuestas. El sistema genera alternativas sobre el mapa actual, las evalúa con heurísticas propias y las presenta para que el diseñador las acepte o las rechace.

> Proyecto de Unidad III — Generación Procedural de Contenido.

## Integrantes

- _Nombre Apellido_ — _rol_
- _Nombre Apellido_ — _rol_
- _Nombre Apellido_ — _rol_

## Requisitos e instalación

- **Unity 6000.3.26f1** (Unity 6.3 LTS), con la plantilla URP. No se necesitan paquetes adicionales.
- Clona el repositorio y ábrelo desde Unity Hub (*Add project from disk*).
- Abre `Assets/Scenes/SampleScene.unity`.
- Menú **Tools ▸ PCG Mazmorras ▸ Crear o actualizar assets de ejemplo**. Esto crea los sprites, los TileSets y las configuraciones en `Assets/MixedInitiativePCG/Data/`. Si ya existen, no los sobrescribe.
- Menú **Tools ▸ PCG Mazmorras ▸ Herramienta de Iniciativa Mixta** y luego **Crear mapa en la escena**.
- (Opcional) **Tools ▸ PCG Mazmorras ▸ Ejecutar autoprueba** verifica que las regeneraciones nunca toquen celdas protegidas y que WFC detecte las contradicciones.

## Dominio y representación

**Dominio:** mazmorras 2D vistas desde arriba (salas, pasillos y puertas, con tesoros y enemigos).

**Representación compartida:** una matriz `MapGrid` de `ancho × alto` enteros. Cada celda guarda el índice de un tile del `TileSet`. WFC, Markov, las heurísticas y el editor trabajan sobre esta misma estructura, y el mapa editable (`DungeonMap`) la serializa en la escena.

| Símbolo | Tile    | Transitable | Rol      | ¿Lo genera el algoritmo?   |
|:-------:|---------|:-----------:|----------|:--------------------------:|
| `#`     | Muro    | no          | —        | sí                         |
| `.`     | Suelo   | sí          | —        | sí                         |
| `+`     | Puerta  | sí          | Door     | sí                         |
| `E`     | Entrada | sí          | Entrance | **no** (la coloca el diseñador) |
| `S`     | Salida  | sí          | Exit     | **no** (la coloca el diseñador) |
| `$`     | Tesoro  | sí          | Treasure | sí                         |
| `M`     | Enemigo | sí          | Enemy    | sí                         |

**Relaciones válidas:** no se escriben a mano, se **aprenden de los ejemplos**. Por ejemplo, una puerta tiene muro a ambos lados y suelo adelante y atrás, y el borde del mapa siempre es muro.

**Cómo se interpreta en el juego:** el jugador entra por `E` y debe llegar a `S` caminando por las celdas transitables (4-vecindad). En el camino encuentra tesoros (`$`) y enemigos (`M`).

**Por qué esta representación:** una matriz de símbolos es la entrada natural de ambos algoritmos. WFC necesita adyacencias entre celdas y Markov necesita secuencias con contexto. Además, los ejemplos se pueden escribir y leer en un archivo de texto.

**Representación alternativa posible:** un grafo de salas, con nodos para las salas y aristas para los pasillos, o tiles más grandes (*meta-tiles* de 3×3) para WFC. Así se garantizaría la forma de las salas, pero se perdería el control a nivel de celda que necesita la edición manual.

**Matrices de entrenamiento** (`Assets/MixedInitiativePCG/Examples/`):

- `dungeon_01.txt` y `dungeon_02.txt`: salas rectangulares, pasillos y puertas. Los usa `Config_Mazmorras`.
- `cave_01.txt`: cuevas orgánicas sin puertas. Las usa `Config_Cuevas`.

Son archivos de texto plano: cada carácter es un tile, y las líneas que empiezan con `//` se ignoran. Para usar otro ejemplo, crea un `.txt` y agrégalo a la lista *Training Examples* de un `PCGConfig`. **No hay que tocar código.**

## Técnicas

### Wave Function Collapse (`WFCGenerator.cs`)

- **Restricciones:** se recorren los ejemplos y, para cada par de celdas vecinas, se registra que el tile B puede estar en la dirección *d* del tile A. También se cuenta la frecuencia de cada tile (su peso) y qué tiles tocan el borde del mapa.
- **Generación:** las celdas editables empiezan con todos los tiles generables posibles y las demás quedan **fijas** con su valor actual. Primero se propaga desde las celdas fijas. Después se repite este ciclo:
  - **Observación:** se elige la celda de menor entropía de Shannon.
  - **Selección:** se elige un tile al azar, ponderado por su frecuencia en los ejemplos.
  - **Propagación:** se eliminan en cadena los tiles incompatibles de los vecinos.
- **Contradicciones:**
  - Si ocurren en la propagación inicial, son *estructurales*: las celdas fijas son incompatibles entre sí. Reintentar no sirve, así que se informa qué celda falla y cuáles son sus vecinos fijos.
  - Si ocurren durante la búsqueda, se **reinicia** la región con otra secuencia aleatoria, hasta `wfcMaxAttempts` veces. Las regiones son pequeñas, así que reiniciar es barato y más simple que el backtracking. Si todos los intentos fallan, la herramienta lo informa, marca la celda en magenta y **no modifica el mapa**.

### Cadenas de Markov (`MarkovGenerator.cs`)

- **Orden de generación:** fila por fila, de arriba hacia abajo y de izquierda a derecha.
- **Contexto (configurable):** el vecino izquierdo (orden 1); izquierdo y superior (orden 2, el valor por defecto); o izquierdo, superior y diagonal (orden 3). Se aprende `P(tile | contexto)` contando en los ejemplos.
- **Límites del mapa:** lo que está fuera del mapa es un símbolo especial **BORDE** que también se aprende de los ejemplos. Por eso la cadena genera muros en el contorno.
- **Backoff:** si un contexto nunca se vio, se usa uno más corto (3 → 2 → 1 → frecuencia global).
- **Regeneración parcial:** las celdas fuera de la región se leen como contexto. Como la cadena solo mira hacia atrás, con *lookahead* también multiplica por `P(vecino fijo derecho | tile)` y `P(vecino fijo inferior | tile)`, para que la región encaje con lo que la rodea.

**Comparación:** WFC respeta estrictamente las adyacencias locales (no deja puertas en el aire), pero puede fallar por contradicción. Markov nunca falla y genera manchas más continuas y orgánicas, pero solo ve hacia atrás y puede dejar zonas desconectadas. Con el algoritmo **Ambos**, la herramienta genera con los dos y ordena todos los resultados por puntaje, así se comparan directamente.

## Heurísticas (`MapEvaluator.cs`)

Cada heurística vale entre 0 y 1 y se combinan con un **promedio ponderado**. Los pesos se pueden editar en la ventana.

| # | Heurística                     | Qué mide                                                                                                       | Por qué importa                                                       |
|---|--------------------------------|----------------------------------------------------------------------------------------------------------------|-----------------------------------------------------------------------|
| H1 | **Conectividad**              | Tamaño de la mayor zona transitable conexa dividido por el total transitable                                    | Las zonas aisladas son contenido inaccesible                          |
| H2 | **Recorrido entrada→salida**  | 0 si no hay camino; si lo hay, 0,6 más hasta 0,4 según el largo del camino BFS. Se penaliza si hay varias E o S | El nivel debe poder completarse y no ser trivial                      |
| H3 | **Proporción de suelo**       | Porcentaje transitable dentro de un rango deseado (35–55 %)                                                    | Evita mapas que son solo muro o un descampado                         |
| H4 | **Accesibilidad de contenido** | Fracción de tesoros y enemigos alcanzables desde la entrada                                                    | Un tesoro inalcanzable es un error de diseño                          |

**Cómo influyen en la generación:**

1. **Alternativas:** se generan N propuestas por algoritmo para la región, se evalúan y se **ordenan**. La mejor queda marcada con ★ como recomendada.
2. **Refinamiento (búsqueda local / hill climbing):** se regeneran repetidamente ventanas pequeñas dentro de la región y un cambio **solo se acepta si mejora el puntaje total**. La ventana muestra la curva de evolución del puntaje.

En ambos casos la herramienta muestra el **antes y el después** (minimapas lado a lado, tabla con los valores de cada heurística y el delta), y el **diseñador toma la decisión final**.

## Uso (ciclo de co-creación)

**Ventana** (Tools ▸ PCG Mazmorras ▸ Herramienta de Iniciativa Mixta):

1. **Generar mapa completo** con WFC, Markov o Ambos. El resultado es una **propuesta**: se ve en la escena como vista previa, con los cambios en celeste.
2. **Aceptar** o **rechazar**. El mapa real solo cambia al aceptar, y se puede deshacer con Ctrl+Z.
3. **Pintar** en la Scene View, por ejemplo la entrada `E` y la salida `S`. Las celdas pintadas quedan **fijas** (en rojo).
4. **Seleccionar** una región, que se marca con un recuadro amarillo. Las celdas verdes son las que se pueden modificar.
5. **Regenerar la selección**, **generar alternativas** o **refinar con heurísticas**. Las zonas protegidas y todo lo que queda fuera de la región **no cambian nunca**. La ventana lo verifica con el mensaje "✔ Ninguna celda protegida…".
6. Repetir los pasos anteriores.

**Herramientas en la Scene View:**

- **Pintar:** clic o arrastrar. Con Shift+clic se usa el cuentagotas.
- **Proteger:** clic o arrastrar. Con Shift se desprotege.
- **Seleccionar:** arrastrar un rectángulo.
- Alt deja navegar la cámara.

**Cambiar recursos sin tocar código:**

- **Otra matriz de entrenamiento:** en el mapa, cambia la *Configuración* a `Config_Cuevas`, o agrega tus `.txt` a un `PCGConfig`.
- **Otros visuales:** en el `PCGConfig`, cambia el TileSet a `TileSet_Hielo`, o arrastra tus propios sprites o prefabs a un `TileDefinition` del TileSet. El mapa se refresca solo.
- **Otro dominio:** crea un TileSet nuevo con otros símbolos y roles. Las heurísticas usan roles y la propiedad *walkable*, no símbolos concretos.

## Estructura del código

```
Assets/MixedInitiativePCG/
├── Examples/                 matrices de entrenamiento (.txt)
├── Data/                     (generado) sprites, TileSets y configuraciones
└── Scripts/
    ├── Runtime/
    │   ├── MapGrid.cs        representación compartida y parser de ejemplos
    │   ├── TileSet.cs        definición de los tiles (símbolo, rol, sprite/prefab)
    │   ├── PCGConfig.cs      configuración (ejemplos, parámetros WFC/Markov/heurísticas)
    │   ├── Generation.cs     interfaz común de los generadores y fábrica
    │   ├── WFCGenerator.cs   Wave Function Collapse
    │   ├── MarkovGenerator.cs cadena de Markov 2D
    │   ├── MapEvaluator.cs   heurísticas
    │   ├── Optimizer.cs      alternativas ordenadas + búsqueda local
    │   └── DungeonMap.cs     contenido editable en la escena (+ visuales)
    └── Editor/
        ├── MixedInitiativeWindow.cs  EditorWindow + interacción con la Scene View (Handles)
        ├── DungeonMapEditor.cs       inspector personalizado
        ├── ExampleAssetsCreator.cs   crea sprites/TileSets/configs de ejemplo
        └── PCGSelfTest.cs            autoprueba
```

## Capturas del proceso de refinamiento

> _Agregar aquí las capturas: mapa inicial → edición manual → regeneración parcial → alternativas ordenadas → refinado (antes/después con puntajes)._

## Enlaces

- Página en itch.io: _pendiente_
