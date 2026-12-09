using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Embodiment.Readings;
using Convai.Modules.Emotion.Components;
using Convai.Runtime.Components;
using Convai.Runtime.Facades;
using Convai.Sample.UI.DebugHub;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Convai.Sample.UI.Emotion
{
    /// <summary>
    ///     Compact runtime overlay for checking emotion config, incoming events, and face output in sample scenes.
    /// </summary>
    public sealed class EmotionStateDebugPanel : MonoBehaviour, ISampleDebugPanel
    {
        private const float HostedPanelHeight = 188f;

        [SerializeField] private ConvaiCharacter _character;
        [SerializeField] private ConvaiEmotionController _emotionController;
        [SerializeField] private bool _autoResolve = true;
        [SerializeField] private bool _showOnStart = true;
        [SerializeField] private int _sortingOrder = 660;

        private readonly List<KeyValuePair<string, float>> _topScores = new();
        private TMP_Text _summaryText;
        private TMP_Text _pipelineText;
        private TMP_Text _rawToFaceText;
        private TMP_Text _diagnosticText;
        private ConvaiEvents _subscribedEvents;
        private int _receivedEventCount;
        private string _lastEventEmotion;
        private int _lastEventIntensity;
        private float _lastEventRealtime = -1f;
        private GameObject _panelRoot;
        private RectTransform _hostedContentRoot;
        private bool _hostedInHub;
        private bool _built;

        public string PanelLabel => "Emotion";
        public Vector2 PreferredDrawerSize => new(560f, 260f);
        public bool IsUiBuilt => _built;

        private void Awake()
        {
            if (!_hostedInHub)
                _hostedInHub = GetComponentInParent<SampleDebugHub>(true) != null;

            if (!_hostedInHub)
            {
                BuildUi();
                gameObject.SetActive(_showOnStart);
            }
        }

        public void ConfigureHosted(RectTransform contentRoot)
        {
            _hostedContentRoot = contentRoot;
            _hostedInHub = true;
        }

        public void EnsureUiBuilt()
        {
            if (!_built)
                BuildUi();
        }

        public void OnPanelShown()
        {
            if (_panelRoot != null)
                _panelRoot.SetActive(true);
        }

        public void OnPanelHidden()
        {
            if (_panelRoot != null)
                _panelRoot.SetActive(false);
        }

        private void OnEnable()
        {
            ResolveReferences();
            SubscribeToEvents();
            Render();
        }

        private void OnDisable()
        {
            UnsubscribeFromEvents();
        }

        private void Update()
        {
            ResolveReferences();
            SubscribeToEvents();
            Render();
        }

        public void SetCharacter(ConvaiCharacter character)
        {
            if (_character == character) return;

            _character = character;
            ResetEventState();
            if (!IsControllerForCharacter(_emotionController, _character))
                _emotionController = null;

            ResolveEmotionController();
            Render();
        }

        public void SetEmotionController(ConvaiEmotionController emotionController)
        {
            if (_character == null && emotionController != null)
            {
                _character = emotionController.GetComponentInParent<ConvaiCharacter>(true);
                ResetEventState();
            }

            _emotionController = IsControllerForCharacter(emotionController, _character)
                ? emotionController
                : null;
            Render();
        }

        private void HandleEmotionChanged(CharacterEmotionChanged e)
        {
            if (_character == null ||
                !string.Equals(e.CharacterId, _character.CharacterId, StringComparison.OrdinalIgnoreCase))
                return;

            _receivedEventCount++;
            _lastEventEmotion = e.Emotion;
            _lastEventIntensity = e.Intensity;
            _lastEventRealtime = Time.realtimeSinceStartup;
            Render();
        }

        private void ResolveReferences()
        {
            if (!_autoResolve) return;

            if (_character == null)
                _character = FindAnyObjectByType<ConvaiCharacter>();

            ResolveEmotionController();
        }

        // Raw backend emotion comes only from the ConvaiEvents tap; the manager may finish
        // initializing after this panel is enabled, so Update keeps retrying.
        private void SubscribeToEvents()
        {
            ConvaiManager manager = ConvaiManager.ActiveManager;
            if (manager == null || !manager.IsInitialized) return;

            ConvaiEvents events = manager.Events;
            if (events == _subscribedEvents) return;

            UnsubscribeFromEvents();
            events.OnCharacterEmotionChanged += HandleEmotionChanged;
            _subscribedEvents = events;
        }

        private void UnsubscribeFromEvents()
        {
            if (_subscribedEvents == null) return;

            _subscribedEvents.OnCharacterEmotionChanged -= HandleEmotionChanged;
            _subscribedEvents = null;
        }

        private void ResetEventState()
        {
            _receivedEventCount = 0;
            _lastEventEmotion = null;
            _lastEventIntensity = 0;
            _lastEventRealtime = -1f;
        }

        private void ResolveEmotionController()
        {
            if (_character == null)
            {
                _emotionController = null;
                return;
            }

            if (IsControllerForCharacter(_emotionController, _character)) return;

            _emotionController = _character.GetComponentInChildren<ConvaiEmotionController>(true) ??
                                 _character.GetComponentInParent<ConvaiEmotionController>(true);
        }

        private static bool IsControllerForCharacter(
            ConvaiEmotionController emotionController,
            ConvaiCharacter character)
        {
            if (emotionController == null || character == null) return false;

            return emotionController.GetComponentInParent<ConvaiCharacter>(true) == character ||
                   character.GetComponentInParent<ConvaiEmotionController>(true) == emotionController;
        }

        private void Render()
        {
            if (!_built) return;

            EmotionDetectionMode detectionMode = _character != null
                ? _character.EmotionDetectionMode
                : EmotionDetectionMode.Off;
            string characterName = _character != null && !string.IsNullOrWhiteSpace(_character.CharacterName)
                ? _character.CharacterName
                : "No character";
            string roomState = _character != null ? _character.SessionState.ToString() : "missing";
            string rawEmotion = _lastEventEmotion ?? "none";
            int rawIntensity = _lastEventIntensity;
            EmotionReading reading = _emotionController != null
                ? _emotionController.Current
                : EmotionReading.Neutral;
            string resolvedEmotion = reading.DominantLabel;
            float resolvedIntensity = reading.DominantScore;

            if (_summaryText != null)
                _summaryText.text =
                    $"{characterName} | Room {roomState} | Mode {FormatMode(detectionMode)}";

            if (_pipelineText != null)
                _pipelineText.text =
                    $"CONFIG {Status(detectionMode != EmotionDetectionMode.Off)}  " +
                    $"EVENT {Status(_receivedEventCount > 0 || rawIntensity > 0)}  " +
                    $"FACE {Status(_emotionController != null)}";

            if (_rawToFaceText != null)
                _rawToFaceText.text =
                    $"event: {FormatEvent(rawEmotion, rawIntensity)}  ->  " +
                    $"face: {resolvedEmotion} {resolvedIntensity:0.00}\n" +
                    $"count: {_receivedEventCount} | age: {FormatEventAge()} | scores: {FormatTopScores(reading.AllScores, 2)}";

            if (_diagnosticText != null)
                _diagnosticText.text = ResolveDiagnostic(detectionMode, rawEmotion, rawIntensity, resolvedEmotion,
                    resolvedIntensity);
        }

        private static string FormatMode(EmotionDetectionMode mode)
        {
            switch (mode)
            {
                case EmotionDetectionMode.Responsive:
                    return "Responsive -> emotion_config.provider=nrclex";
                case EmotionDetectionMode.Accurate:
                    return "Accurate -> emotion_config.provider=llm";
                default:
                    return "Off -> no emotion_config";
            }
        }

        private static string Status(bool ok) => ok ? "OK" : "--";

        private static string FormatEvent(string rawEmotion, int rawIntensity)
        {
            if (rawIntensity <= 0) return "none";

            return $"{rawEmotion} scale {rawIntensity}/3";
        }

        private string ResolveDiagnostic(
            EmotionDetectionMode detectionMode,
            string rawEmotion,
            int rawIntensity,
            string resolvedEmotion,
            float resolvedIntensity)
        {
            if (_character == null)
                return "MISSING CHARACTER: assign ConvaiCharacter.";

            if (_emotionController == null)
                return "NO FACE OUTPUT: add/assign ConvaiEmotionController.";

            if (detectionMode == EmotionDetectionMode.Off)
                return "EMOTIONS OFF: set Detection Mode to Responsive or Accurate.";

            if (rawIntensity <= 0)
                return "WAITING FOR EVENT: talk to character; expected bot-emotion after response.";

            if (!IsNeutral(rawEmotion) && IsNeutral(resolvedEmotion) && resolvedIntensity <= 0f)
                return "MAPPING ISSUE: event arrived but face stayed neutral. Check taxonomy/profile.";

            return "OK: event is reaching Unity and controller has face output.";
        }

        private static bool IsNeutral(string emotion) =>
            string.Equals(emotion, "neutral", StringComparison.OrdinalIgnoreCase);

        private string FormatEventAge()
        {
            if (_lastEventRealtime < 0f) return "none";

            float elapsed = Mathf.Max(0f, Time.realtimeSinceStartup - _lastEventRealtime);
            return $"{elapsed:0.0}s ago";
        }

        private string FormatTopScores(IReadOnlyDictionary<string, float> scores, int maxCount)
        {
            if (scores == null || scores.Count == 0) return "none";

            EmotionScoreRanking.CollectTopScores(scores, maxCount, _topScores);
            if (_topScores.Count == 0) return "neutral";

            string result = string.Empty;
            for (int i = 0; i < _topScores.Count; i++)
            {
                if (i > 0) result += " | ";
                result += $"{_topScores[i].Key} {_topScores[i].Value:0.00}";
            }

            return result;
        }

        private void BuildUi()
        {
            if (_built) return;

            Transform uiParent = _hostedInHub ? _hostedContentRoot : transform;
            if (_hostedInHub)
            {
                _panelRoot = SampleDebugUi.CreateHostedRoot("EmotionPanel", uiParent, HostedPanelHeight);
                _panelRoot.SetActive(false);
                uiParent = _panelRoot.transform;
            }
            else
            {
                SampleDebugUi.EnsureStandaloneCanvas(gameObject, _sortingOrder);
            }

            GameObject panel = SampleDebugUi.CreateUiObject("Panel", uiParent);
            Image panelImage = panel.AddComponent<Image>();
            panelImage.color = new Color(0.045f, 0.048f, 0.055f, 0.9f);

            RectTransform panelRect = panel.GetComponent<RectTransform>();
            if (_hostedInHub)
            {
                panelRect.anchorMin = Vector2.zero;
                panelRect.anchorMax = Vector2.one;
                panelRect.offsetMin = Vector2.zero;
                panelRect.offsetMax = Vector2.zero;
            }
            else
            {
                panelRect.anchorMin = new Vector2(0f, 0f);
                panelRect.anchorMax = new Vector2(0f, 0f);
                panelRect.pivot = new Vector2(0f, 0f);
                panelRect.anchoredPosition = new Vector2(24f, 24f);
                panelRect.sizeDelta = new Vector2(560f, 188f);
            }

            VerticalLayoutGroup panelLayout = panel.AddComponent<VerticalLayoutGroup>();
            panelLayout.padding = new RectOffset(14, 14, 10, 10);
            panelLayout.spacing = 6f;
            panelLayout.childForceExpandWidth = true;
            panelLayout.childForceExpandHeight = false;

            SampleDebugUi.AddText(panel.transform, "Emotion Debug", 18f, FontStyles.Bold);
            _summaryText = SampleDebugUi.AddText(panel.transform, "Resolving...", 12f, FontStyles.Normal,
                new Color(0.78f, 0.82f, 0.86f, 1f));
            _pipelineText = SampleDebugUi.AddText(panel.transform, string.Empty, 13f, FontStyles.Bold,
                new Color(0.70f, 0.86f, 0.96f, 1f));
            _rawToFaceText = AddReading(panel.transform);
            _diagnosticText = SampleDebugUi.AddText(panel.transform, string.Empty, 12f, FontStyles.Bold,
                new Color(0.94f, 0.86f, 0.62f, 1f));

            _built = true;
            Render();
        }

        private static TMP_Text AddReading(Transform parent)
        {
            GameObject card = SampleDebugUi.CreateUiObject("Reading", parent);
            Image image = card.AddComponent<Image>();
            image.color = new Color(0.02f, 0.022f, 0.026f, 0.62f);
            LayoutElement layout = card.AddComponent<LayoutElement>();
            layout.minHeight = 56f;
            layout.flexibleWidth = 1f;

            TMP_Text text = SampleDebugUi.AddText(card.transform, string.Empty, 12f, FontStyles.Normal, Color.white);
            RectTransform rect = text.GetComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(10f, 8f);
            rect.offsetMax = new Vector2(-10f, -8f);
            text.alignment = TextAlignmentOptions.MidlineLeft;
            return text;
        }

    }
}
