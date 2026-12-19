using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace PseudoVR.Client.Diagnostics
{
    /// <summary>
    /// Captures Unity warnings/errors/exceptions, writes all Unity logs to
    /// persistentDataPath/latest.log, and displays recent problems in-game.
    /// All file/UI work is performed on Unity's main thread.
    /// </summary>
    public sealed class DiagnosticLogger : MonoBehaviour
    {
        private sealed class LogEntry
        {
            public string Level;
            public string Message;
            public string Timestamp;
        }

        private const long MaxLogFileBytes = 2 * 1024 * 1024;
        private const int MaxVisibleEntries = 6;
        private const int MaxTcpMessageLength = 900;

        private readonly ConcurrentQueue<LogEntry> _pending =
            new ConcurrentQueue<LogEntry>();

        private readonly Queue<string> _visibleEntries =
            new Queue<string>();

        private readonly StringBuilder _fileBatch = new StringBuilder();

        private string _logPath;
        private Text _overlayText;
        private GameObject _overlayPanel;
        private bool _subscribed;

        public event Action<string, string> DiagnosticRaised;

        public string LogPath => _logPath;

        private void Awake()
        {
            _logPath = Path.Combine(
                Application.persistentDataPath,
                "latest.log"
            );

            try
            {
                Directory.CreateDirectory(Application.persistentDataPath);
                File.WriteAllText(
                    _logPath,
                    "=== PseudoVR client log ===" + Environment.NewLine,
                    Encoding.UTF8
                );
            }
            catch (Exception ex)
            {
                Debug.LogError("[DIAG] Could not initialize log file: " + ex.Message);
            }

            CreateOverlay();

            Application.logMessageReceivedThreaded += OnUnityLog;
            _subscribed = true;

            Debug.Log("[DIAG] Logging initialized. File: " + _logPath);
        }

        private void OnUnityLog(
            string condition,
            string stackTrace,
            LogType type)
        {
            string level;

            switch (type)
            {
                case LogType.Warning:
                    level = "WARN";
                    break;

                case LogType.Error:
                case LogType.Assert:
                case LogType.Exception:
                    level = "ERROR";
                    break;

                default:
                    level = "INFO";
                    break;
            }

            string message = condition ?? string.Empty;

            if (!string.IsNullOrEmpty(stackTrace) &&
                type != LogType.Log)
            {
                message += Environment.NewLine + stackTrace;
            }

            _pending.Enqueue(new LogEntry
            {
                Level = level,
                Message = message,
                Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")
            });
        }

        private void Update()
        {
            _fileBatch.Length = 0;

            while (_pending.TryDequeue(out LogEntry entry))
            {
                string cleanMessage = entry.Message
                    .Replace("\r", " ")
                    .Replace("\n", " | ");

                _fileBatch.Append('[')
                    .Append(entry.Timestamp)
                    .Append("] [")
                    .Append(entry.Level)
                    .Append("] ")
                    .Append(cleanMessage)
                    .AppendLine();

                if (entry.Level == "WARN" || entry.Level == "ERROR")
                {
                    AddVisibleEntry(
                        "[" + entry.Level + "] " + cleanMessage
                    );

                    DiagnosticRaised?.Invoke(
                        entry.Level,
                        TruncateForTcp(cleanMessage)
                    );
                }
            }

            if (_fileBatch.Length > 0)
                AppendLogBatch(_fileBatch.ToString());
        }

        private void AppendLogBatch(string text)
        {
            try
            {
                FileInfo info = new FileInfo(_logPath);

                if (info.Exists && info.Length > MaxLogFileBytes)
                {
                    File.WriteAllText(
                        _logPath,
                        "=== PseudoVR client log (rotated) ===" +
                        Environment.NewLine,
                        Encoding.UTF8
                    );
                }

                File.AppendAllText(_logPath, text, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                // Avoid Debug.Log here: it would recursively enter this logger.
                System.Diagnostics.Debug.WriteLine(
                    "PseudoVR diagnostic file write failed: " + ex.Message
                );
            }
        }

        private void AddVisibleEntry(string entry)
        {
            _visibleEntries.Enqueue(entry);

            while (_visibleEntries.Count > MaxVisibleEntries)
                _visibleEntries.Dequeue();

            if (_overlayText != null)
                _overlayText.text = string.Join("\n", _visibleEntries.ToArray());

            if (_overlayPanel != null)
                _overlayPanel.SetActive(true);
        }

        private static string TruncateForTcp(string message)
        {
            string safe = (message ?? string.Empty)
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Replace("|", "/");

            if (safe.Length > MaxTcpMessageLength)
                safe = safe.Substring(0, MaxTcpMessageLength) + "...";

            return safe;
        }

        private void CreateOverlay()
        {
            GameObject canvasObject = new GameObject(
                "PseudoVR Diagnostics Canvas",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster)
            );

            canvasObject.transform.SetParent(transform, false);

            Canvas canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;

            CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080, 1920);
            scaler.matchWidthOrHeight = 0.5f;

            _overlayPanel = new GameObject(
                "Diagnostics Panel",
                typeof(RectTransform),
                typeof(Image)
            );

            _overlayPanel.transform.SetParent(canvasObject.transform, false);

            RectTransform panelRect =
                _overlayPanel.GetComponent<RectTransform>();

            panelRect.anchorMin = new Vector2(0.02f, 1f);
            panelRect.anchorMax = new Vector2(0.98f, 1f);
            panelRect.pivot = new Vector2(0.5f, 1f);
            panelRect.anchoredPosition = new Vector2(0f, -12f);
            panelRect.sizeDelta = new Vector2(0f, 260f);

            Image panelImage = _overlayPanel.GetComponent<Image>();
            panelImage.color = new Color(0.05f, 0.05f, 0.05f, 0.88f);
            panelImage.raycastTarget = false;

            GameObject textObject = new GameObject(
                "Diagnostics Text",
                typeof(RectTransform),
                typeof(Text)
            );

            textObject.transform.SetParent(_overlayPanel.transform, false);

            RectTransform textRect =
                textObject.GetComponent<RectTransform>();

            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(14f, 12f);
            textRect.offsetMax = new Vector2(-14f, -12f);

            _overlayText = textObject.GetComponent<Text>();
            _overlayText.font = Font.CreateDynamicFontFromOSFont("Arial", 18);
            _overlayText.fontSize = 18;
            _overlayText.color = Color.white;
            _overlayText.alignment = TextAnchor.UpperLeft;
            _overlayText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _overlayText.verticalOverflow = VerticalWrapMode.Overflow;
            _overlayText.raycastTarget = false;

            _overlayPanel.SetActive(false);
        }

        private void OnDestroy()
        {
            if (_subscribed)
            {
                Application.logMessageReceivedThreaded -= OnUnityLog;
                _subscribed = false;
            }
        }
    }
}
