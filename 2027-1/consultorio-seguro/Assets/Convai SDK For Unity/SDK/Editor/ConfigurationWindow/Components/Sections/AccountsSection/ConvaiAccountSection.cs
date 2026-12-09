using Convai.Editor.UI;
using System;
using System.Globalization;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Editor.Diagnostics;
using Convai.Editor.Services;
using Convai.Editor.Settings.Services;
using Convai.PlatformApi;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using Convai.Runtime.Logging;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.ConfigurationWindow.Components.Sections
{
    /// <summary>
    ///     Account page of Convai Home.
    ///     Displays account details, API key status, and usage statistics.
    /// </summary>
    internal sealed class ConvaiAccountSection : ConvaiWindowSection
    {
        /// <summary>Navigation id of this section.</summary>
        internal const string SECTION_NAME = "account";

        private const string NoApiKeyText = "Set a valid API key to view account usage.";
        private const string LoadFailedText = "Unable to load usage data. Check your API key and network, then refresh.";
        private const float UsageBarHeight = 6f;

        private static readonly GUIContent DetailsTitle = new("Account Details");
        private static readonly GUIContent ApiKeyTitle = new("API Key");
        private static readonly GUIContent UsagesTitle = new("Usage");
        private static readonly GUIContent PlanLabel = new("Plan");
        private static readonly GUIContent ExpiryLabel = new("Plan Expiry");
        private static readonly GUIContent RenewalLabel = new("Quota Renewal");
        private static readonly GUIContent RefreshButton = new("Refresh", "Load the account usage again.");
        private static readonly GUIContent ManageButton = new(
            "Manage In Settings", "API key entry and validation live in " + ConvaiEditorMenu.SettingsPage + ".");

        private readonly ConfigurationWindowContext _context;

        private readonly Usage[] _usages =
        {
            new("Interaction Usage"), new("ElevenLabs Usage"), new("Core API Usage"), new("Pixel Streaming Usage")
        };

        private ConvaiSetupFinding _credentials;
        private string _planName = "-";
        private string _planExpiry = "-";
        private string _quotaRenewal = "-";
        private string _usageStatus;
        private bool _showRetry;
        private bool _hasUsage;
        private bool _isFetchInProgress;
        private int _requestVersion;

        internal ConvaiAccountSection(ConfigurationWindowContext context)
        {
            _context = context;
            _context?.RefreshApiKeyAvailability(false);
            if (HasApiKey)
                _usageStatus = "Open this section to load account usage.";
            else
                SetNoUsage(NoApiKeyText, false);

            if (_context != null) _context.ApiKeyAvailabilityChanged += OnApiKeyAvailabilityChanged;
        }

        private static bool HasApiKey => ConvaiSettings.Instance != null && ConvaiSettings.Instance.HasApiKey;

        /// <summary>
        ///     Starts fetching account usage data before the section is visible,
        ///     so the data is ready when the user navigates to this section.
        /// </summary>
        internal void PreWarmData() => FetchUsage(RefreshApiKeyAvailability());

        internal override void OnShown()
        {
            ApiKeyValidationService.SavedKeyChecked += RefreshCredentials;
            RefreshCredentials();
            FetchUsage(RefreshApiKeyAvailability());
        }

        internal override void OnHidden()
        {
            ApiKeyValidationService.SavedKeyChecked -= RefreshCredentials;
            CancelPendingOperations();
        }

        internal override void OnClosed()
        {
            OnHidden();
            if (_context != null) _context.ApiKeyAvailabilityChanged -= OnApiKeyAvailabilityChanged;
        }

        internal override void Draw()
        {
            using (ConvaiEditorSections.Fixed(Glyphs.Identity, DetailsTitle))
            {
                Theme.KeyValueRow(PlanLabel, _planName);
                Theme.KeyValueRow(ExpiryLabel, _planExpiry);
                Theme.KeyValueRow(RenewalLabel, _quotaRenewal);
            }

            using (ConvaiEditorSections.Fixed(Glyphs.Profile, ApiKeyTitle))
            {
                ConvaiSetupStatus.Row(_credentials.Severity, _credentials.Title, _credentials.Message);
                GUILayout.Space(Theme.SpaceS);
                if (Theme.GhostButtonRow(ManageButton) == 0)
                    // Opening a window from inside the layout pass corrupts the surrounding layout.
                    EditorApplication.delayCall += ConvaiConfigurationWindowEditor.OpenSettingsWindow;
            }

            using (ConvaiEditorSections.Fixed(Glyphs.Range, UsagesTitle))
            {
                Theme.Paragraph(_usageStatus, Theme.MutedWrapped);
                if (_showRetry && Theme.GhostButtonRow(RefreshButton) == 0)
                    EditorApplication.delayCall += () => FetchUsage();

                foreach (Usage usage in _usages) DrawUsage(usage);
            }
        }

        private static void DrawUsage(Usage usage)
        {
            Theme.KeyValueRow(usage.Label, usage.Text);
            Rect bar = GUILayoutUtility.GetRect(0f, UsageBarHeight, GUILayout.ExpandWidth(true));
            bar.xMin += Theme.ContentInset;
            bar.xMax -= Theme.ContentInset;
            Theme.FillRounded(bar, Theme.InnerBg, UsageBarHeight * 0.5f);
            if (usage.Fraction > 0f)
                Theme.FillRounded(
                    new Rect(bar.x, bar.y, bar.width * usage.Fraction, bar.height), Theme.Accent, UsageBarHeight * 0.5f);
            GUILayout.Space(Theme.SpaceS);
        }

        private bool RefreshApiKeyAvailability() =>
            _context != null ? _context.RefreshApiKeyAvailability(false) : HasApiKey;

        private void RefreshCredentials()
        {
            ApiKeyValidationService.CheckSavedKeyIfStale();
            _credentials = ConvaiProjectSetupReport.CheckCredentials();
            Repaint();
        }

        private void OnApiKeyAvailabilityChanged(bool available)
        {
            _credentials = ConvaiProjectSetupReport.CheckCredentials();
            CancelPendingOperations();
            FetchUsage(available);
        }

        /// <summary>Cancels pending requests and prevents stale updates.</summary>
        private void CancelPendingOperations()
        {
            _requestVersion++;
            _isFetchInProgress = false;
        }

        private void FetchUsage(bool validApiKey = true)
        {
            if (_isFetchInProgress) return;

            int requestId = ++_requestVersion;
            _ = FetchUsageAsync(validApiKey, requestId);
        }

        private async Task FetchUsageAsync(bool validApiKey, int requestId)
        {
            if (!validApiKey)
            {
                SetNoUsage("API key validation failed. Please update your API key.", false);
                return;
            }

            if (!HasApiKey)
            {
                SetNoUsage(NoApiKeyText, false);
                return;
            }

            _isFetchInProgress = true;
            // A refresh keeps the usage on screen until the new values arrive, so the loading line
            // shows only while there is nothing loaded yet.
            if (!_hasUsage) SetUsageStatus("Loading account usage...", false);

            try
            {
                using ConvaiPlatformClient client = ConvaiEditorRest.CreateProjectClient();
                UserUsageData usage = await client.GetUsageAsync();
                if (requestId != _requestVersion) return;

                ShowUsage(usage);
            }
            catch (Exception ex)
            {
                if (requestId != _requestVersion) return;

                ConvaiLogger.Exception($"Error fetching API usage data: {ex.Message}", LogCategory.REST);
                SetNoUsage(LoadFailedText, true);
            }
            finally
            {
                if (requestId == _requestVersion) _isFetchInProgress = false;
            }
        }

        private void ShowUsage(UserUsageData usageData)
        {
            UserUsageData.UsageData data = usageData.Data;
            if (data == null)
            {
                SetNoUsage("No usage data returned for this API key.", false);
                return;
            }

            _planName = !string.IsNullOrEmpty(data.PlanName) ? data.PlanName : "-";
            _planExpiry = FormatExpiryDate(data.ExpiryTimestamp);
            _quotaRenewal = FormatQuotaRenewal(data.ExpiryTimestamp);
            _usages[0].Set(data.InteractionUsage.Usage, data.InteractionUsage.Limit);
            _usages[1].Set(data.ElevenlabsUsage.Usage, data.ElevenlabsUsage.Limit);
            _usages[2].Set(data.CoreApiUsage.Usage, data.CoreApiUsage.Limit);
            _usages[3].Set(data.PixelStreamingUsage.Usage, data.PixelStreamingUsage.Limit);
            _hasUsage = true;
            SetUsageStatus("Usage data updated.", false);
        }

        private void SetNoUsage(string message, bool showRetry)
        {
            _planName = "-";
            _planExpiry = "-";
            _quotaRenewal = "-";
            foreach (Usage usage in _usages) usage.Set(0, 0);
            _hasUsage = false;
            SetUsageStatus(message, showRetry);
        }

        private void SetUsageStatus(string message, bool showRetry)
        {
            _usageStatus = message;
            _showRetry = showRetry;
            Repaint();
        }

        private static string FormatExpiryDate(string expiryTimestamp)
        {
            if (string.IsNullOrEmpty(expiryTimestamp))
                return "-";

            if (!DateTime.TryParse(expiryTimestamp, CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out DateTime date))
                return expiryTimestamp.Length >= 10 ? expiryTimestamp[..10] : expiryTimestamp;

            int daysRemaining = (date.Date - DateTime.Today).Days;
            string daysText = daysRemaining switch
            {
                > 0 => $"(in {daysRemaining} days)",
                0 => "(today)",
                _ => "(expired)"
            };

            return $"{date:yyyy-MM-dd} {daysText}";
        }

        private static string FormatQuotaRenewal(string expiryTimestamp)
        {
            if (string.IsNullOrEmpty(expiryTimestamp))
                return "-";

            if (!DateTime.TryParse(expiryTimestamp, CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out DateTime expiryDate))
                return "-";

            DateTime today = DateTime.Today;
            int renewalDay = Math.Min(expiryDate.Day, DateTime.DaysInMonth(today.Year, today.Month));
            DateTime nextRenewal = new(today.Year, today.Month, renewalDay);

            if (nextRenewal <= today)
            {
                nextRenewal = nextRenewal.AddMonths(1);
                renewalDay = Math.Min(expiryDate.Day, DateTime.DaysInMonth(nextRenewal.Year, nextRenewal.Month));
                nextRenewal = new DateTime(nextRenewal.Year, nextRenewal.Month, renewalDay);
            }

            int daysRemaining = (nextRenewal - today).Days;
            string daysText = daysRemaining > 0 ? $"(in {daysRemaining} days)" : "(today)";

            return $"{nextRenewal:yyyy-MM-dd} {daysText}";
        }

        /// <summary>One quota: its current use against its limit.</summary>
        private sealed class Usage
        {
            internal Usage(string label) => Label = new GUIContent(label);

            internal GUIContent Label { get; }
            internal string Text { get; private set; } = "0 / 0";
            internal float Fraction { get; private set; }

            internal void Set(float current, float limit)
            {
                Fraction = limit > 0 ? Mathf.Clamp01(current / limit) : 0f;
                Text = $"{current:N0} / {limit:N0}";
            }
        }
    }
}
