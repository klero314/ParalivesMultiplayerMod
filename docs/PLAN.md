# Paralives Online: plan del proyecto

Juego analizado: Steam build 27266132, Unity 6000.3.21f1 (Mono), BepInEx 5.4.23.5. Fecha: 24-12-2026.

## Meta

Hasta 4 jugadores en el mismo pueblo. Cada uno crea su Para, vive en la misma casa o en otra, y tiene su propio trabajo, dinero, necesidades, deseos y eventos. Publicable y estable frente a actualizaciones del juego.

## Decisión de arquitectura

**El host simula todo. Los clientes apagan la simulación, reciben el estado y solo envían órdenes.**

Lo que lo hace posible, comprobado en el código:

- La lógica vive en 387 sistemas que se ejecutan en una lista (`SystemManager.SystemsToUpdate`). Se pueden quitar uno a uno sin parchearlos.
- El estado está en clases `[Serializable]` separadas de los objetos visuales (`AssetCharacterData`, `AssetHouseholdData`, `AssetLotData`).
- Los sistemas visuales leen ese estado. Con la misma cola de interacciones y el mismo clip, el cliente dibuja lo mismo, con IK y objetos en la mano.
- Las órdenes del jugador pasan por un solo método (`AddToInteractionQueueOfSelectedCharactersFromPlayerInput`).
- El juego incluye Steam Networking Sockets y lobbies (`Facepunch.Steamworks`).

Descartado:

| Alternativa | Motivo |
|---|---|
| Enviar solo posición y clip (mod anterior) | Pierde anclaje a objetos e IK: poses rotas |
| Ejecutar la misma interacción en ambos lados (mod anterior, junio) | Hay azar y tiempos distintos: las simulaciones divergen |
| Pantalla dividida interna por jugador (`MaxPlayerCount = 4`) | Unas 500 referencias fijas al jugador 0 y doble coste gráfico |

El código del mod anterior no se reutiliza: se compiló para Unity 2020.3. Sus documentos sí han servido.

## Lo que ya funciona (M0 y M1)

Medido con dos copias del juego en este PC, conectadas por red local:

| Prueba | Otra casa | Misma casa |
|---|---|---|
| Misma acción en ambos lados | 99,9 % | 99,9 % |
| Mismo clip de animación | 100 % | 99,6 % |
| Error de posición, mediana / p95 | 0,00 / 0,43 m | 0,02 / 0,46 m |
| Muestras | 2472 | 753 |

El mundo pesa 16,7 MB comprimido y se envía en unos 3 s.

## Hitos

| Hito | Estado |
|---|---|
| **M2 Vida propia** | Hecho: necesidades, emociones, relaciones, dinero, trabajo, inventario, objetos, cartas y ventanas |
| **M3 Hogares** | Hecho: crear familia, comprar casa, eventos y dinero por hogar |
| **M4 Construcción** | Hecho: el solar editado se compara y viaja entero si cambian los muros; los muebles, como diferencias |
| **M5 Internet** | Escrito: relé de Steam, invitaciones, expulsar, volver a entrar. **Falta probarlo entre dos cuentas de Steam** |
| **M6 Beta** | Hasta 4 jugadores, copia de seguridad, panel en español e inglés, comprobación de versión, grabador de sesiones. **Falta una beta con personas** |
| **M7 Lanzamiento** | Zip listo con `tools\release.ps1`. Falta publicarlo en Nexus Mods y GitHub |

## Cómo viaja cada cosa

| Qué | Cómo | Archivo |
|---|---|---|
| Posición, acciones y animación | Instantánea 10 veces por segundo | `Replication.cs` |
| Datos de personajes, hogares y mundo | Campos que cambian; el cliente devuelve solo una lista cerrada de campos de su hogar | `DataSync.cs` |
| Objetos | Huella por objeto; clave = solar + número, porque el juego repite números entre solares | `ItemSync.cs` |
| Muros, suelos, compra y venta | Solar completo o repetición de la compra con el mismo identificador | `LotSync.cs` |
| Familias y personajes nuevos | Su carpeta de la partida, comprimida | `NewArrivals.cs` |
| Cartas, efectos y ventanas | El host los ejecuta; las ventanas se abren en la pantalla de quien las causó | `Outcomes.cs` |
| «Hogar actual» único | El host cambia de contexto por cada hogar remoto | `HouseholdContext.cs` |

## Beta: qué se graba y cómo se revisa

Solo en la compilación beta (`-p:Beta=true`, `release.ps1 -Beta`). `BetaReport.cs` guarda cada sesión en `ParalivesOnline reports`, junto a las partidas. Los invitados envían la suya al host cada 3 s, así que la carpeta del host lo tiene todo, aunque el juego se cierre de golpe. No se sube nada a internet.

- Errores y avisos (con cuántas veces se repiten), rendimiento cada 10 s y cierres bruscos de la sesión anterior.
- Qué fue de cada orden: si empezó, cuánto esperó y cómo acabó.
- Diferencias entre host e invitado en datos, objetos, posición y animación, si duran tres comprobaciones seguidas (unos 45 s con dos casas).
- Notas con foto que mandan los jugadores desde F8.

`node tools\report.mjs` resume la última sesión, lo peor primero. No detecta lo que se ve feo pero es igual en los dos lados: para eso están las notas.

## Riesgos

1. **«Hogar actual» es único en el juego** (más de 500 usos). Es el mayor riesgo y el grueso de M3. Mitigación: ejecutar los sistemas afectados una vez por hogar, cambiando el contexto.
2. **Actualizaciones.** El juego está en acceso anticipado y ya cambió de motor. Mitigación: el mod avisa si falta un sistema; exige la misma versión en ambos lados.
3. **Pérdida de partidas.** El cliente juega sobre una copia (`Online.saved`) y no autoguarda. El host guarda una copia antes de cada sesión y conserva las cinco últimas.
4. **El menú pausa y las historias (storyboards)** suponen un solo jugador. En sesión, abrir una ventana ya no pausa a todos.
5. **Distribución.** Steam Workshop solo admite mods de datos, no de código, según las fuentes consultadas. Por eso el destino es Nexus Mods. No se distribuye ningún archivo ni código del juego.

## Límites actuales

- Las partidas por Steam no se han probado entre dos ordenadores.
- El host confía en los cambios que un invitado hace en su propio hogar, por ejemplo el dinero. Es para jugar con amigos, no con desconocidos.
- La conexión por red local no tiene contraseña ni cifrado: solo en redes de confianza.
- Si el host cierra, la sesión termina. El mundo queda en su partida.
- Si dos personas construyen en el mismo solar a la vez, vale lo último que llegue.
- Algunas casas prediseñadas del juego repiten números de objeto. Una orden sobre uno de ellos puede ir a su gemelo; ocurre también sin el mod.
- Si se ordena dejar a un bebé en el suelo justo cuando el juego ya lo está haciendo solo, el bebé puede quedarse ocupado cerca de un minuto. Sale del código del juego; no se ha comprobado sin el mod.
