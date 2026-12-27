# Paralives Online: desarrollo

Cómo compilar y probar el mod. Plan y estado: [PLAN.md](PLAN.md).

## Probar tú solo, en un PC

```powershell
powershell -ExecutionPolicy Bypass -File tools\testenv.ps1
```

Abre dos copias del juego. La ventana **host** es tuya; la **client** la maneja un bot.

1. En tu ventana, carga o crea una partida y ten un hogar en juego.
2. Pulsa **F8** y luego **Host this game**.
3. El bot entra solo, toma otro hogar y da órdenes cada 8 s.

| Opción | Efecto |
|---|---|
| `-HostAuto -Test home` | Bañarse, ducharse, cocinar, comer y dormir, en el hogar del invitado |
| `-HostAuto -Test cook` | Solo cocinar y comer |
| `-HostAuto -Test birth` | Un parto de gemelos en el hogar del invitado |
| `-HostAuto -Test misc` | Invitar, adoptar y vender la casa, como invitado |
| `-HostAuto -Test see` | Que los jugadores se vean siempre y los vecinos caminen con animación |
| `-HostAuto -Test life` | Buscar trabajo y usar el teléfono, pintar la casa, dormir y viajar con el mapa, como invitado |
| `-HostAuto -Test orders` | Órdenes del invitado que se perdían: médico, ordenador con silla, interrumpir una caminata |
| `-HostAuto -Test beta` | Provoca fallos para comprobar que el informe de la beta los recoge |
| `-HostAuto -Test chat` | El chat llega a ambos lados y cada uno ve los dos nombres; deja `chat.png` en `testenv\*\data` |
| `-HostAuto -Test card` | Solo la prueba de conversar y jugar una carta |
| `-House same` | El bot vive en tu misma casa |
| `-HostAuto` | Ambos lados automáticos, con todas las pruebas |
| `-HostAuto -Test family` | Solo la prueba de crear familia y comprar casa |
| `-Stop` | Cierra las dos copias |

Con `-HostAuto`, los resultados salen como `TEST … PASS|FAIL` en `testenv\*\BepInEx\LogOutput.log`. Además:

- `node tools\compare.mjs` compara lo que vieron ambos lados.
- `node tools\player3.mjs` añade un tercer jugador sin abrir otra copia del juego.

## Publicar

`powershell -ExecutionPolicy Bypass -File tools\release.ps1` crea en `dist\` el instalador (`ParalivesOnline-<versión>-Setup.exe`) y el `.zip` para instalar a mano. `tools\test-installer.ps1` prueba el instalador en carpetas falsas. Con `-Beta`, la versión que graba las sesiones; `node tools\report.mjs` resume la última. Instrucciones para jugadores: [INSTALL.txt](INSTALL.txt).

Las copias usan `testenv\`: no tocan tus partidas ni la instalación de Steam. Necesitan unos 15 GB de RAM libres entre las dos.

## Estructura

| Archivo | Función |
|---|---|
| `src/Session.cs` | Host, unión, envío del mundo, instantáneas |
| `src/Replication.cs` | Estado de cada personaje |
| `src/Patches.cs` | Cambios en el juego |
| `src/DataSync.cs`, `ItemSync.cs`, `LotSync.cs`, `NewArrivals.cs` | Datos, objetos, construcción y personajes nuevos |
| `src/Outcomes.cs`, `HouseholdContext.cs`, `Births.cs` | Efectos, cartas, nacimientos y contexto de cada hogar |
| `src/Net.cs`, `Steam.cs` | Red local y Steam |
| `src/BetaReport.cs` | Grabador de sesiones, solo en la beta |
| `src/Presence.cs` | Qué personajes tienen modelo en cada PC |
| `src/Pickers.cs` | Ventanas de «elige un personaje» |
| `src/Panel.cs` | Panel F8 |
| `src/Social.cs` | Chat y nombre del jugador sobre su Para |
| `installer/` | Instalador (Inno Setup) y sus imágenes |
| `src/TestDriver.cs`, `SelfTest.cs`, `HomeTest.cs`, `MiscTest.cs` | Bot y pruebas |
| `reference/` | Juego descompilado, solo local, nunca publicar |
