using System;
using UnityEngine;

namespace ParalivesOnline
{
    // F8 panel.
    public class Panel : MonoBehaviour
    {
        public const int Port = 7890;
        private bool _open;
        private string _address = "127.0.0.1", _error = "";

        private void OnGUI()
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.F8) { _open = !_open; Event.current.Use(); }
            var s = Session.Instance;
            if (Steam.PendingInvite != 0 || s.Status == "choose") _open = true;
            if (!_open) { Typing = false; return; }
            GUILayout.BeginArea(new Rect(20, 20, 320, BetaReport.On ? 460 : 400), GUI.skin.box);
            GUILayout.Label("Paralives Online   " + T(s.Status));
            bool loaded = SavedGameManager.Instance != null && SavedGameManager.Instance.IsGameLoaded;
            if (s.Status == "choose") Choose(s);
            else if (Session.Active || s.Server != null)
            {
                if (Session.IsHost)
                {
                    foreach (var p in s.Peers.ToArray())
                    {
                        GUILayout.BeginHorizontal();
                        GUILayout.Label(p.Name + "   " + (p.Ready ? HouseholdManager.Instance.GetHouseholdByGUID(p.Household)?.Data.GetHouseholdName() : T("joining")));
                        if (GUILayout.Button(T("Kick"), GUILayout.Width(50))) p.Close();
                        GUILayout.EndHorizontal();
                    }
                    if (Steam.Hosting && GUILayout.Button(T("Invite friends (Steam)"))) Steam.Invite();
                }
                if (BetaReport.On) Beta();
                if (GUILayout.Button(T("Leave"))) s.Leave();
            }
            else
            {
                GUI.enabled = loaded;
                if (GUILayout.Button(T("Host this game"))) Try(() => s.Host(Port));
                GUI.enabled = !loaded;
                if (Steam.PendingInvite != 0)
                {
                    if (GUILayout.Button(T("Accept invitation: my own household"))) Steam.JoinInvite(false);
                    if (GUILayout.Button(T("Accept invitation: live with the host"))) Steam.JoinInvite(true);
                }
                GUILayout.Label(T("Local network address:"));
                _address = GUILayout.TextField(_address);
                if (GUILayout.Button(T("Join: my own household"))) Try(() => s.Join(_address, Port, false));
                if (GUILayout.Button(T("Join: live with the host"))) Try(() => s.Join(_address, Port, true));
                GUI.enabled = true;
                if (BetaReport.On)
                {
                    GUILayout.Label(T("Beta: errors, performance and what characters do are recorded while you play online."));
                    BetaReport.Share = GUILayout.Toggle(BetaReport.Share, T("When I join, send my record to the host"));
                    if (GUILayout.Button(T("Open the reports folder"))) { System.IO.Directory.CreateDirectory(BetaReport.Folder); Application.OpenURL("file:///" + BetaReport.Folder); }
                }
            }
            GUILayout.Label(_error);
            GUILayout.EndArea();
        }

        private string _note = "";
        public static bool Typing;   // the game must not take the letters as shortcuts

        private void Beta()
        {
            GUILayout.Label(T("Beta: something wrong or to improve?"));
            GUI.SetNextControlName("note");
            _note = GUILayout.TextField(_note, 300);
            Typing = GUI.GetNameOfFocusedControl() == "note";
            if (!GUILayout.Button(T("Send note with a picture"))) return;
            BetaReport.Note(_note);
            _note = "";
            Typing = _open = false;
        }

        private Vector2 _scroll;

        private void Choose(Session s)
        {
            GUILayout.Label(T("Who do you want to play?"));
            if (GUILayout.Button(T("Create my own family"))) Try(s.CreateFamily);
            GUILayout.Label(T("Or move in with an existing one:"));
            _scroll = GUILayout.BeginScrollView(_scroll);
            foreach (var h in HouseholdManager.Instance.AllHouseholds)
                if (h.Data.Characters.Count > 0 && h.Data.OwnedLots.Count > 0 && GUILayout.Button($"{h.Data.GetHouseholdName()} ({h.Data.Characters.Count})")) { s.PlayAs(h.GUID); break; }
            GUILayout.EndScrollView();
        }

        // English text is the key; players on a Spanish system see the translation.
        internal static string T(string english) =>
            Application.systemLanguage == SystemLanguage.Spanish && Spanish.TryGetValue(english, out string s) ? s : english;

        private static readonly System.Collections.Generic.Dictionary<string, string> Spanish = new System.Collections.Generic.Dictionary<string, string>
        {
            ["Beta: errors, performance and what characters do are recorded while you play online."] = "Beta: mientras juegas en línea se registran errores, rendimiento y lo que hacen los personajes.",
            ["When I join, send my record to the host"] = "Al unirme, enviar mi registro al anfitrión",
            ["Open the reports folder"] = "Abrir la carpeta de informes",
            ["Beta: something wrong or to improve?"] = "Beta: ¿algo va mal o se puede mejorar?",
            ["Send note with a picture"] = "Enviar nota con una foto",
            ["Player"] = "Jugador",
            ["Press Enter to chat"] = "Pulsa Enter para chatear",
            ["Kick"] = "Expulsar",
            ["joining"] = "entrando",
            ["Invite friends (Steam)"] = "Invitar amigos (Steam)",
            ["Leave"] = "Salir",
            ["Host this game"] = "Abrir esta partida a amigos",
            ["Accept invitation: my own household"] = "Aceptar invitación: mi propio hogar",
            ["Accept invitation: live with the host"] = "Aceptar invitación: vivir con el anfitrión",
            ["Local network address:"] = "Dirección en la red local:",
            ["Join: my own household"] = "Unirse: mi propio hogar",
            ["Join: live with the host"] = "Unirse: vivir con el anfitrión",
            ["Who do you want to play?"] = "¿Con quién quieres jugar?",
            ["Create my own family"] = "Crear mi propia familia",
            ["Or move in with an existing one:"] = "O elegir un hogar que ya existe:",
            ["hosting"] = "partida abierta",
            ["joining through Steam"] = "entrando por Steam",
            ["choose"] = "elige hogar",
            ["creating"] = "crea tu familia y compra una casa",
            ["moving in"] = "mudándose",
            ["playing"] = "jugando",
            ["connection lost"] = "se perdió la conexión",
            ["not admitted: check that everyone has the same game and mod version, and that there is room"] = "no admitido: comprobad que tenéis la misma versión del juego y del mod, y que hay sitio",
            ["the lobby is closed"] = "la partida ya no está abierta",
            ["the host has another mod version"] = "el anfitrión tiene otra versión del mod",
            ["could not reach the host"] = "no se pudo llegar al anfitrión",
        };

        private void Try(Action a)
        {
            _error = "";
            try { a(); }
            catch (Exception e) { _error = e.Message; Plugin.Log.LogWarning(e); }
        }
    }
}
