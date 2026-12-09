using System.Text;
using Convai.Editor.ConfigurationWindow.Content;
using Convai.Editor.Settings.Services;
using Convai.Editor.UI;
using Convai.Editor.Utilities;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.ConfigurationWindow.Components.Sections
{
    /// <summary>
    ///     Help page of Convai Home: the SDK and Unity versions, links to the dashboard,
    ///     documentation, changelog and community, and the support-info export.
    /// </summary>
    internal sealed class ConvaiContactSection : ConvaiWindowSection
    {
        /// <summary>Navigation id of this section. Kept from when the page was called Contact Us.</summary>
        internal const string SECTION_NAME = "contact-us";

        private static readonly (GUIContent Label, string Url)[] Links =
        {
            (new GUIContent("Dashboard", ConvaiEditorLinks.DashboardHomeUrl), ConvaiEditorLinks.DashboardHomeUrl),
            (new GUIContent("Documentation", ConvaiEditorLinks.DocsUnitySdkUrl), ConvaiEditorLinks.DocsUnitySdkUrl),
            (new GUIContent("Changelog", ConvaiEditorLinks.ChangelogUrl), ConvaiEditorLinks.ChangelogUrl),
            (new GUIContent("Forum", ConvaiEditorLinks.DeveloperForumUrl), ConvaiEditorLinks.DeveloperForumUrl),
            (new GUIContent("YouTube", ConvaiEditorLinks.YouTubeUrl), ConvaiEditorLinks.YouTubeUrl)
        };

        private static readonly GUIContent CopyButton = new(
            "Copy Support Info", "Copies environment details (never the API key) for support tickets.");

        private readonly string _version =
            $"Convai SDK {ConvaiSDK.Version}  ·  Unity {UnityEngine.Application.unityVersion}";

        private readonly GUIContent _header;
        private readonly string _subheader;

        internal ConvaiContactSection()
        {
            ConvaiConfigurationContent content = ConvaiConfigurationContent.Instance;
            _header = new GUIContent(content.ContactHeader);
            _subheader = content.ContactSubheader;
        }

        internal override void Draw()
        {
            using (ConvaiEditorSections.Fixed(Glyphs.Section, _header))
            {
                Theme.Paragraph(_subheader, Theme.MutedWrapped);
                GUILayout.Space(Theme.SpaceXS);
                Theme.Paragraph(_version, Theme.BodyWrapped);

                GUILayout.Space(Theme.SpaceS);
                int clicked = Theme.GhostButtonRow(Links[0].Label, Links[1].Label, Links[2].Label);
                if (clicked >= 0) UnityEngine.Application.OpenURL(Links[clicked].Url);
                GUILayout.Space(Theme.SpaceXS);
                clicked = Theme.GhostButtonRow(Links[3].Label, Links[4].Label);
                if (clicked >= 0) UnityEngine.Application.OpenURL(Links[clicked + 3].Url);

                GUILayout.Space(Theme.SpaceXS);
                if (Theme.GhostButtonRow(CopyButton) == 0)
                {
                    EditorGUIUtility.systemCopyBuffer = BuildSupportInfo();
                    Toast("Support info copied");
                }

                GUILayout.Space(Theme.SpaceS);
                Theme.Paragraph($"Support: {ConvaiEditorLinks.SupportEmail}", Theme.MutedWrapped);
            }
        }


        private static string BuildSupportInfo()
        {
            ConvaiSettings settings = ConvaiSettings.Instance;

            var builder = new StringBuilder();
            builder.AppendLine($"Convai SDK: {ConvaiSDK.Version}");
            builder.AppendLine($"Unity: {UnityEngine.Application.unityVersion}");
            builder.AppendLine($"OS: {SystemInfo.operatingSystem}");
            builder.AppendLine($"Active Build Target: {EditorUserBuildSettings.activeBuildTarget}");
            if (settings != null)
            {
                builder.AppendLine($"Environment: {settings.ApiEnvironment}");
                builder.AppendLine($"API Key Configured: {settings.HasApiKey}");
                if (settings.ApiEnvironment == ConvaiApiEnvironment.Custom)
                    builder.AppendLine($"Realtime Server URL: {settings.ServerUrl}");
                builder.AppendLine($"Transcript System: {settings.TranscriptSystemEnabled}");
                builder.AppendLine($"Notification System: {settings.NotificationSystemEnabled}");
                builder.AppendLine($"Background Policy: {settings.BackgroundPolicy}");
                builder.AppendLine($"Global Log Level: {settings.GlobalLogLevel}");
            }

            foreach ((string symbol, _, _) in ScriptingDefineToggleService.FeatureDefines)
                builder.AppendLine($"{symbol}: {ScriptingDefineToggleService.IsDefined(symbol)}");

            return builder.ToString();
        }
    }
}
