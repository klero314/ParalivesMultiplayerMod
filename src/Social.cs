using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Setting;
using Steamworks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ParalivesOnline
{
    // Chat, and the name of each player above the Para they have selected. Drawn with the game's own font and panel.
    public class Social : MonoBehaviour
    {
        private const int MaxText = 200, MaxName = 32, Lines = 8;
        private const float Fade = 12f, Every = 0.5f;

        private static Social _me;
        public static readonly List<string> Log = new List<string>();
        public static List<(string name, ulong character)> Players = new List<(string, ulong)>();

        private GameObject _canvas;
        private TMP_InputField _input;
        private TMP_Text _log;
        private CanvasGroup _box;
        private RectTransform _logBox;
        private readonly List<(RectTransform box, TMP_Text text)> _tags = new List<(RectTransform, TMP_Text)>();
        private Image _panel;
        private TMP_Text _style;
        private float _next, _lastMessage;
        private ulong _mine;
        public static bool Typing => _me?._input != null && _me._input.isFocused;

        private void Awake() => _me = this;

        // Nothing another player sends may act as formatting, break lines or fill the screen.
        public static string Clean(string s, int max)
        {
            s = new string((s ?? "").Select(c => char.IsControl(c) ? ' ' : c == '<' ? '‹' : c == '>' ? '›' : c).ToArray()).Trim();
            return s.Length > max ? s.Substring(0, max) : s;
        }

        private static string MyName => Clean(Steam.Available ? SteamClient.Name : Panel.T("Player"), MaxName);

        // Steam says who a player is; on the local network they say it themselves.
        private static string NameOf(Peer p) => p.Nick ?? p.Name;

        public static void Say(string text)
        {
            text = Clean(text, MaxText);
            if (text == "" || !Session.Active) return;
            if (Session.IsHost) Relay(MyName, text);
            else Session.Instance.Server.Send(Msg.Chat, w => w.Write(text));
        }

        private static void Relay(string name, string text)
        {
            Add(name, text);
            foreach (var p in Session.Instance.Peers) if (p.HasWorld) p.Send(Msg.Chat, w => { w.Write(name); w.Write(text); });
        }

        private static void Add(string name, string text)
        {
            Log.Add($"<b>{name}:</b> {text}");
            if (Log.Count > Lines) Log.RemoveAt(0);
            if (_me != null) _me._lastMessage = Time.unscaledTime;
        }

        public static void FromClient(Peer peer, Msg type, BinaryReader r)
        {
            if (type == Msg.Who)
            {
                string claimed = Clean(r.ReadString(), MaxName);
                if (!peer.FromSteam && claimed != "") peer.Nick = claimed;
                ulong character = r.ReadUInt64();
                peer.Looking = peer.Ready && Session.Owns(peer, character) ? character : 0;
                return;
            }
            string text = Clean(r.ReadString(), MaxText);
            if (text != "") Relay(NameOf(peer), text);
        }

        public static void FromHost(Msg type, BinaryReader r)
        {
            if (type == Msg.Chat) { Add(Clean(r.ReadString(), MaxName), Clean(r.ReadString(), MaxText)); return; }
            var players = new List<(string, ulong)>();
            for (int n = r.ReadInt32(); n > 0; n--) players.Add((Clean(r.ReadString(), MaxName), r.ReadUInt64()));
            Players = players;
        }

        private void Exchange()
        {
            ulong selected = PlayerManager.Instance.HybridPlayer1.Player.GetSelectedCharacterGUID();
            if (selected != 0) _mine = selected;   // with nobody selected the name stays on the last one
            if (Session.IsClient)
            {
                if (Session.Instance.Status == "playing") Session.Instance.Server.Send(Msg.Who, w => { w.Write(MyName); w.Write(_mine); });
                return;
            }
            Players = Session.Instance.Peers.Where(p => p.Ready).Select(p => (NameOf(p), p.Looking)).Prepend((MyName, _mine)).ToList();
            foreach (var p in Session.Instance.Peers)
                if (p.HasWorld && p.Backlog < 5) p.Send(Msg.Who, w => { w.Write(Players.Count); foreach (var (name, c) in Players) { w.Write(name); w.Write(c); } });
        }

        private void Update()
        {
            bool online = Session.Active && SavedGameManager.Instance != null && SavedGameManager.Instance.IsGameLoaded;
            if (!Session.Active && Session.Instance.Server == null) { Log.Clear(); Players.Clear(); _mine = 0; }
            if (online && _canvas == null) Build();
            if (_canvas == null) return;
            bool show = online && UI.GetOrNull<UIEscapeMenu>(-1)?.IsVisible != true;
            _canvas.SetActive(show);
            if (!show) return;
            if (Time.unscaledTime >= _next) { _next = Time.unscaledTime + Every; Exchange(); }

            var selected = EventSystem.current.currentSelectedGameObject;
            if ((Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) && !Panel.Typing
                && (selected == null || selected.GetComponent<TMP_InputField>() == null)) Open();

            _box.alpha = Typing ? 1f : 0.6f;
            _log.text = string.Join("\n", Log);
            _logBox.gameObject.SetActive(Log.Count > 0 && (Typing || Time.unscaledTime - _lastMessage < Fade));
        }

        public static void Open() => _me?._input?.ActivateInputField();

        private void Submit(string text)
        {
            Say(text);
            _input.text = "";
        }

        // A frame later: the Enter or Escape that closed the box must not reach the game as a shortcut.
        private IEnumerator Release()
        {
            yield return null;
            if (!_input.isFocused && EventSystem.current.currentSelectedGameObject == _input.gameObject) EventSystem.current.SetSelectedGameObject(null);
        }

        private void LateUpdate()
        {
            if (_canvas == null || !_canvas.activeSelf) return;
            var player = PlayerManager.Instance.HybridPlayer1;
            var camera = player.HybridCamera.Camera;
            int used = 0;
            foreach (var group in Players.Where(p => p.character != 0).GroupBy(p => p.character))
            {
                if (player.IsInTownMap()) break;
                var c = CharacterManager.Instance.GetCharacterByGUID(group.Key);
                if (c == null || !c.IsVisualLoaded) continue;
                var visual = CharacterManager.Instance.GetLoadedCharacterVisual(group.Key);
                if (visual == null || !visual.gameObject.activeInHierarchy || !visual.IsVisible) continue;   // another floor
                var at = camera.WorldToViewportPoint(c.Data.Position + Vector3.up * (CharacterHeightManager.Instance.GetHeight(group.Key) + Settings.Get<ThoughtBubbles>().Offset));
                if (at.z <= 0 || at.x < 0 || at.x > 1 || at.y < 0 || at.y > 1) continue;
                if (used == _tags.Count) _tags.Add(NewTag());
                var (box, text) = _tags[used++];
                box.gameObject.SetActive(true);
                text.text = string.Join(", ", group.Select(p => p.name));
                box.sizeDelta = new Vector2(text.preferredWidth + text.fontSize * 1.2f, text.fontSize * 1.6f);
                box.anchorMin = box.anchorMax = at;
            }
            for (; used < _tags.Count; used++) _tags[used].box.gameObject.SetActive(false);
        }

        // ---------- look ----------

        private void Build()
        {
            var notification = Resources.FindObjectsOfTypeAll<UINotificationItem>().FirstOrDefault();
            var game = UI.Instance?.CommonUIManager;
            if (notification == null || game == null) return;   // the game's interface is not up yet
            _style = notification.LabelNotificationText.GetComponent<TMP_Text>();
            _panel = notification.GetComponentsInChildren<Image>(true).Where(i => i.sprite != null && i != notification.ImageCharacterPortrait)
                .OrderByDescending(i => i.rectTransform.rect.width * i.rectTransform.rect.height).FirstOrDefault();
            Plugin.Log.LogInfo($"chat look: font {_style.font.name} {_style.fontSize} {_style.color}, panel {_panel?.sprite.name} {_panel?.color}");

            _canvas = new GameObject("ParalivesOnlineSocial", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            _canvas.transform.SetParent(transform, false);
            var canvas = _canvas.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var theirs = game.GetComponentInParent<Canvas>();   // UIManager.Canvas is left empty by the game
            canvas.sortingOrder = (theirs != null ? theirs.sortingOrder : 0) + 1;
            var from = game.GetComponent<CanvasScaler>();
            var scaler = _canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = from.uiScaleMode;
            scaler.referenceResolution = from.referenceResolution;
            scaler.screenMatchMode = from.screenMatchMode;
            scaler.matchWidthOrHeight = from.matchWidthOrHeight;

            float f = _style.fontSize, width = f * 24;

            // Bottom centre: the game keeps its portraits on the left and the clock on the right.
            var input = NewPanel("input", _canvas.transform);
            Place(input, new Vector2(0.5f, 0), new Vector2(0, f * 0.6f), new Vector2(width, f * 2.2f));
            _box = input.gameObject.AddComponent<CanvasGroup>();
            var area = new GameObject("area", typeof(RectTransform), typeof(RectMask2D)).GetComponent<RectTransform>();
            area.SetParent(input, false);
            Stretch(area, f * 0.7f, f * 0.2f);
            var typed = NewText(area);
            var hint = NewText(area);
            Stretch(typed.rectTransform, 0, 0);
            Stretch(hint.rectTransform, 0, 0);
            typed.richText = false;
            typed.textWrappingMode = TextWrappingModes.NoWrap;
            hint.text = Panel.T("Press Enter to chat");
            hint.alpha = 0.55f;
            input.gameObject.SetActive(false);   // the field wires its caret when enabled, with everything already set
            _input = input.gameObject.AddComponent<TMP_InputField>();
            _input.textViewport = area;
            _input.textComponent = (TextMeshProUGUI)typed;
            _input.placeholder = hint;
            _input.fontAsset = _style.font;
            _input.pointSize = f;
            _input.characterLimit = MaxText;
            _input.richText = false;
            _input.customCaretColor = true;
            _input.caretColor = _style.color;
            _input.onSubmit.AddListener(Submit);
            _input.onEndEdit.AddListener(_ => StartCoroutine(Release()));
            input.gameObject.SetActive(true);

            _logBox = NewPanel("log", _canvas.transform);
            Place(_logBox, new Vector2(0.5f, 0), new Vector2(0, f * 3.2f), new Vector2(width, 0));
            var layout = _logBox.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset((int)(f * 0.7f), (int)(f * 0.7f), (int)(f * 0.5f), (int)(f * 0.5f));
            layout.childControlHeight = layout.childControlWidth = true;
            _logBox.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _log = NewText(_logBox);
            _log.alignment = TextAlignmentOptions.TopLeft;
            _tags.Clear();
        }

        private RectTransform NewPanel(string name, Transform parent)
        {
            var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            image.transform.SetParent(parent, false);
            if (_panel != null)
            {
                image.sprite = _panel.sprite;
                image.type = _panel.type;
                image.pixelsPerUnitMultiplier = _panel.pixelsPerUnitMultiplier;
                image.material = _panel.material;
                image.color = _panel.color;
            }
            else image.color = Color.white;
            return image.rectTransform;
        }

        private TMP_Text NewText(Transform parent)
        {
            var text = new GameObject("text", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            text.transform.SetParent(parent, false);
            text.font = _style.font;
            text.fontSharedMaterial = _style.fontSharedMaterial;
            text.fontSize = _style.fontSize;
            text.color = _style.color;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.raycastTarget = false;
            return text;
        }

        private (RectTransform, TMP_Text) NewTag()
        {
            var box = NewPanel("name", _canvas.transform);
            box.GetComponent<Image>().raycastTarget = false;   // clicks go to the Para
            box.pivot = new Vector2(0.5f, 0);
            box.anchoredPosition = Vector2.zero;
            box.SetAsFirstSibling();   // the chat is drawn over names
            var text = NewText(box);
            Stretch(text.rectTransform, 0, 0);
            text.alignment = TextAlignmentOptions.Center;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.fontStyle = FontStyles.Bold;
            return (box, text);
        }

        private static void Place(RectTransform t, Vector2 anchor, Vector2 position, Vector2 size)
        {
            t.anchorMin = t.anchorMax = t.pivot = anchor;
            t.anchoredPosition = position;
            t.sizeDelta = size;
        }

        private static void Stretch(RectTransform t, float x, float y)
        {
            t.anchorMin = Vector2.zero;
            t.anchorMax = Vector2.one;
            t.offsetMin = new Vector2(x, y);
            t.offsetMax = new Vector2(-x, -y);
        }
    }
}
