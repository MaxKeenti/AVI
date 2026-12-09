using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.CharacterApi.Contracts.Model;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Convai.Editor.SceneTagging
{
    internal delegate Task<PageCharacterListItem> SceneTaggerListPage(int limit, int offset, CancellationToken token);

    /// <summary>Account character list for the Setup page: paged browsing, whole-account search, thumbnail lookup. No Unity UI.</summary>
    internal sealed class SceneTaggerCharacterCatalog
    {
        internal const int PageSize = 24;
        private const int SweepPageSize = 50;
        private const string AvatarKey = "avatar_image", SquareAvatarKey = "avatar_image_square", PlaceholderKey = "modelPlaceholder";

        private readonly SceneTaggerListPage _list;
        private readonly string _savePath, _account;
        private readonly List<CharacterListItem> _pages = new();
        private List<CharacterListItem> _everything;
        private string _query = "";

        /// <param name="savePath">
        ///     JSON file the loaded list is kept in, so reopening the window or the editor needs no list request.
        ///     Null keeps the list in memory only.
        /// </param>
        /// <param name="account">Identifies the credentials and endpoint; a list saved for another account is ignored.</param>
        internal SceneTaggerCharacterCatalog(SceneTaggerListPage list, string savePath = null, string account = null)
        {
            _list = list;
            _savePath = savePath;
            _account = account ?? "";
            Restore();
        }

        internal IReadOnlyList<CharacterListItem> Visible { get; private set; } = Array.Empty<CharacterListItem>();
        internal int Total { get; private set; }
        internal bool Loading { get; private set; }
        internal bool Loaded { get; private set; }
        internal bool HasMore => _everything == null && Loaded && _pages.Count < Total;
        internal bool NeedsSearchLoad => _query.Length > 0 && _everything == null;
        /// <summary>A query is waiting on the whole-account sweep, so an empty result is not final yet.</summary>
        internal bool Searching => Loading && NeedsSearchLoad;

        internal string Query
        {
            get => _query;
            set { value ??= ""; if (_query == value) return; _query = value; Filter(); }
        }

        internal async Task LoadMoreAsync(CancellationToken token)
        {
            if (Loading) return;
            Loading = true;
            try
            {
                if (NeedsSearchLoad) await LoadEverythingAsync(token);
                else if (_everything == null)
                {
                    PageCharacterListItem page = await _list(PageSize, _pages.Count, token);
                    _pages.AddRange(page.Items ?? new List<CharacterListItem>());
                    Total = page.Total;
                }
                // A query typed while that page was in flight arrives too late for the branch above and
                // its own LoadMoreAsync call is dropped by the Loading guard, so this load owns it.
                if (NeedsSearchLoad) await LoadEverythingAsync(token);
                Loaded = true;
                Filter();
                Save();
            }
            finally { Loading = false; }
        }

        /// <summary>
        ///     Drops the saved list and loads the first page from the account again. The file is replaced only
        ///     when that succeeds, so a failed refresh still reopens with the previous list.
        /// </summary>
        internal Task RefreshAsync(CancellationToken token)
        {
            if (Loading) return Task.CompletedTask;
            _pages.Clear();
            _everything = null;
            Total = 0;
            Loaded = false;
            Filter();
            return LoadMoreAsync(token);
        }

        private void Restore()
        {
            if (_savePath == null || !File.Exists(_savePath)) return;
            try
            {
                var saved = JsonConvert.DeserializeObject<SavedList>(File.ReadAllText(_savePath));
                if (saved?.Items == null || saved.Account != _account) return;
                if (saved.Complete) _everything = saved.Items; else _pages.AddRange(saved.Items);
                Total = saved.Total;
                Loaded = true;
                Filter();
            }
            // A damaged file only costs one list request.
            catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) { }
        }

        private void Save()
        {
            if (_savePath == null) return;
            var saved = new SavedList { Account = _account, Total = Total, Complete = _everything != null, Items = _everything ?? _pages };
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_savePath));
                File.WriteAllText(_savePath, JsonConvert.SerializeObject(saved));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { Debug.LogWarning("Scene Auto Tagger could not save the character list: " + exception.Message); }
        }

        private sealed class SavedList
        {
            public string Account;
            public int Total;
            public bool Complete;
            public List<CharacterListItem> Items;
        }

        private async Task LoadEverythingAsync(CancellationToken token)
        {
            var all = new List<CharacterListItem>();
            for (int offset = 0; ;)
            {
                PageCharacterListItem page = await _list(SweepPageSize, offset, token);
                if (page.Items == null || page.Items.Count == 0) break;
                all.AddRange(page.Items);
                offset += page.Items.Count;
                if (offset >= page.Total) break;
            }
            _everything = all;
            Total = all.Count;
        }

        private void Filter()
        {
            IEnumerable<CharacterListItem> source = _everything ?? _pages;
            Visible = _query.Length == 0
                ? source.ToList()
                : source.Where(c => (c.CharacterName ?? "").IndexOf(_query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        /// <summary>
        ///     Candidate thumbnail URLs, best first. The full-body <c>avatar_image</c> under the model-type
        ///     object is a PNG; <c>modelPlaceholder</c> and <c>avatar_image_square</c> follow as fallbacks
        ///     (the square avatar is served as WebP, which Unity cannot decode, and the placeholder host is
        ///     not always reachable).
        /// </summary>
        internal static IEnumerable<string> ThumbnailUrls(CharacterListItem item)
        {
            if (item?.ModelDetails == null) yield break;
            string avatar = Nested(item, AvatarKey);
            if (IsHttp(avatar)) yield return avatar;
            if (item.ModelDetails.TryGetValue(PlaceholderKey, out object placeholder) && IsHttp(placeholder as string)) yield return (string)placeholder;
            string square = Nested(item, SquareAvatarKey);
            if (IsHttp(square)) yield return square;
        }

        /// <summary>The best thumbnail URL, or null. See <see cref="ThumbnailUrls" />.</summary>
        internal static string ThumbnailUrl(CharacterListItem item) => ThumbnailUrls(item).FirstOrDefault();

        private static string Nested(CharacterListItem item, string key)
        {
            foreach (object value in item.ModelDetails.Values)
            {
                string url = value switch
                {
                    JObject json => json.Value<string>(key),
                    IDictionary<string, object> dictionary => dictionary.TryGetValue(key, out object nested) ? nested as string : null,
                    _ => null
                };
                if (IsHttp(url)) return url;
            }
            return null;
        }

        private static bool IsHttp(string url) => !string.IsNullOrEmpty(url) && url.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    }
}
