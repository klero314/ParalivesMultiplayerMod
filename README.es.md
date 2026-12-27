# Paralives Online

[English](README.md) · **Español**

Juega a Paralives con tus amigos, de 2 a 4 jugadores en el mismo pueblo. Vivid en la misma casa o cada uno en la suya, con vuestro propio dinero, trabajo, necesidades y relaciones.

![Dos personajes en casa, en una sesión de dos jugadores](docs/images/1-together.jpg)

> **Beta abierta.** Puede haber fallos: haz copia de tus partidas. Es un mod no oficial hecho por fans, sin relación con los creadores de Paralives. Necesitas tener el juego.

## Qué puedes hacer

- Compartir hogar con el anfitrión, tomar uno que ya existe, o crear tu propia familia y comprar una casa.
- Dar órdenes a tus personajes: cocinar, ducharse, dormir, trabajar, conversar, jugar cartas, viajar, ir al médico.
- Construir y decorar tu casa. Los demás ven los cambios.
- Tener bebés, adoptar e invitar a vecinos.
- Invitar a tus amigos por Steam, sin abrir puertos. También funciona en red local.

![La casa vista desde arriba](docs/images/3-house.jpg)

## Instalar

Todos los jugadores necesitan **la misma versión del mod y del juego**, en Windows.

1. Descarga `ParalivesOnline-<versión>-Setup.exe` desde [Releases](../../releases).
2. Cierra el juego y ejecútalo. Encuentra Paralives e instala BepInEx 5 si no lo tienes.

Windows puede avisar de "editor desconocido" porque el instalador no está firmado. Si prefieres no usarlo, instala el `.zip` a mano:

1. Instala [BepInEx 5.4.23](https://github.com/BepInEx/BepInEx/releases) (x64, Mono) en la carpeta de Paralives.
2. Extrae el zip sobre la carpeta de Paralives. Debe quedar `BepInEx\plugins\ParalivesOnline\ParalivesOnline.dll`.

**Desinstalar:** Configuración de Windows > Aplicaciones > Paralives Online. Si usaste el zip, borra `BepInEx\plugins\ParalivesOnline`.

## Jugar

**Anfitrión**
1. Carga tu partida y pulsa **F8**.
2. Pulsa **Abrir esta partida a amigos** y luego **Invitar amigos (Steam)**.

**Amigo**
1. Quédate en el menú principal y acepta la invitación de Steam.
2. Pulsa **F8** y elige **mi propio hogar** o **vivir con el anfitrión**.

En red local, el amigo escribe la dirección del anfitrión en el panel F8 (puerto TCP 7890). Esa conexión no tiene contraseña ni cifrado: úsala solo en una red de confianza.

Ya conectados, pulsa **Enter** para chatear. El nombre de Steam de cada jugador flota sobre el Para que tiene seleccionado.

## Conviene saber

- El mundo está en la partida del anfitrión. Cuando el anfitrión sale, la sesión termina.
- Antes de que entren los amigos se hace una copia de la partida. Las 5 últimas quedan en `ParalivesOnline backups`, junto a tus partidas.
- El tiempo es compartido: cualquiera puede pausar o cambiar la velocidad para todos.
- Juega con gente de confianza. El anfitrión acepta lo que un invitado cambia en su propio hogar, por ejemplo el dinero.
- Si el juego se actualiza, espera a que se confirme que el mod funciona con esa versión.

## Límites conocidos

- Lo han jugado dos personas en dos PC. Admite tres y cuatro jugadores, pero no se ha probado con personas reales.
- Si dos personas construyen en el mismo solar a la vez, vale el último cambio.
- Hacia las 22:00 del juego bajan los fps. Lo hace el propio juego, y en línea se nota más.
- En algunas casas prediseñadas del juego, una orden sobre un objeto puede ir a otro idéntico.

## Privacidad: qué registra la beta

La beta registra las sesiones en línea para encontrar fallos: errores, rendimiento, CPU, gráfica, RAM y versión de Windows, las órdenes que das y los datos de personajes que difieren entre los PC, que pueden incluir nombres y textos que escribiste. También guarda las notas con foto que decidas enviar.

No registra tu nombre de Windows ni de Steam, ni tu voz. La foto que envías con una nota es tu pantalla: se ven los nombres de los jugadores y el chat. **Nada se sube a internet.** El registro del invitado va al PC del anfitrión, y puedes desactivarlo en el panel F8 antes de entrar. Más detalles en [BETA.txt](docs/BETA.txt).

## Avisar de un fallo

1. Durante la partida, pulsa **F8**, describe el problema y pulsa **Enviar nota con una foto**.
2. Al terminar, el anfitrión abre F8 en el menú principal y pulsa **Abrir la carpeta de informes**.
3. Abre un [issue](../../issues) con la versión del mod, qué pasó y si eras anfitrión o invitado.

Un issue es público. Revisa el informe antes de adjuntarlo, porque puede contener nombres de tus personajes, textos y fotos.

## Desarrollo

Cómo compilar y probar: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md). Este repositorio no contiene código ni archivos del juego, salvo el arte de Paralives en las imágenes del instalador y las capturas.

## Créditos

Usa [BepInEx](https://github.com/BepInEx/BepInEx) y [HarmonyX](https://github.com/BepInEx/HarmonyX). Instalador hecho con [Inno Setup](https://jrsoftware.org/isinfo.php). Licencias de terceros: [THIRD-PARTY.txt](installer/THIRD-PARTY.txt). Paralives y su arte pertenecen a sus dueños.

## Licencia

El código del mod tiene [licencia MIT](LICENSE): puedes usarlo, cambiarlo y compartirlo si conservas el aviso. No cubre el arte de Paralives ni las capturas.
