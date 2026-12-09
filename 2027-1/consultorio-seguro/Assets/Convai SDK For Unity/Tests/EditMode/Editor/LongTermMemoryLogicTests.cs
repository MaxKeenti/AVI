using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory;
using Convai.Api.Transport;
using Convai.Editor.Services;
using Convai.PlatformApi;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     The Long-Term Memory section: pick a character, click an end user, and work with the memories that character
    ///     keeps for them. End-user deactivation and memory deletion stay apart, and the section reports only what the
    ///     API confirmed: deleted=false, empty replies and errors stay visible as failed items, and asynchronous
    ///     deletion requests stay pending until a check shows what the API still lists.
    /// </summary>
    public class LongTermMemoryLogicTests
    {
        private const string CharacterId = "00000000-0000-4000-8000-000000000042";
        private const string OtherCharacterId = "11111111-0000-4000-8000-000000000043";

        // Route replies that stand for an HTTP failure instead of a JSON body.
        private const string Forbidden = "<403>";
        private const string ServerError = "<500>";

        private static readonly string[] OverclaimingWords = { "erase", "permanently", "everywhere", "all data" };

        private readonly List<(string Title, string Message, string Ok)> _confirmations = new();
        private readonly Dictionary<string, Func<JObject, string>> _routes = new();
        private readonly List<LongTermMemorySceneCharacter> _sceneCharacters = new();
        private bool _confirmResult;
        private string _editorEndUserId;
        private string _playerEndUserId;
        private LongTermMemoryLogic _logic;
        private RecordingApiTransport _transport;

        [SetUp]
        public void SetUp()
        {
            _confirmations.Clear();
            _routes.Clear();
            _sceneCharacters.Clear();
            _confirmResult = true;
            _editorEndUserId = null;
            _playerEndUserId = null;
            ConvaiLongTermMemorySection.TryTakePendingScope(out _);
            _transport = new RecordingApiTransport { Respond = Respond };
            _logic = new LongTermMemoryLogic(null,
                () => new ConvaiPlatformClient(
                    new ConvaiPlatformOptions(new Uri("https://api.convai.com/"), ConvaiCredential.ApiKey("test-api-key")),
                    _transport),
                (title, message, ok) =>
                {
                    _confirmations.Add((title, message, ok));
                    return _confirmResult;
                },
                () => _sceneCharacters,
                () => _editorEndUserId,
                () => _playerEndUserId);
        }

        [TearDown]
        public void TearDown()
        {
            _logic.Dispose();
            ConvaiLongTermMemorySection.TryTakePendingScope(out _);
        }

        [Test]
        public async Task Deactivation_HasItsOwnConfirmationAndCancelSendsNothing()
        {
            await ShowWithEndUsersAsync("u1", "u2");
            _logic.SetEndUserSelected("u1", true);
            _confirmResult = false;

            await _logic.DeactivateSelectedEndUsersAsync();

            var confirmation = _confirmations.Single();
            Assert.That(confirmation.Title, Is.EqualTo("Deactivate End Users?"));
            Assert.That(confirmation.Ok, Is.EqualTo("Deactivate"));
            Assert.That(confirmation.Message, Does.Contain("does not delete their memories"));
            Assert.That(confirmation.Message, Does.Contain("same end-user ID starts with no memories"));
            AssertNoOverclaim(confirmation.Message);
            Assert.That(RequestPaths(), Has.No.Member("user/end-users/delete"));
            Assert.That(EndUserItems().Select(item => item.Id), Is.EqualTo(new[] { "u1", "u2" }));
            Assert.That(EndUserItems()[0].IsSelected, Is.True);
        }

        [Test]
        public async Task Deactivation_RemovesOnlyConfirmedUsersAndKeepsEachFailureSelectedWithItsReason()
        {
            await ShowWithEndUsersAsync("u1", "u2", "u3", "u4", "u5");
            _routes["user/end-users/delete"] = body => body.Value<string>("end_user_id") switch
            {
                "u1" => "{\"message\":\"End user deleted successfully.\",\"end_user_id\":\"u1\",\"deleted\":true}",
                "u2" => "{\"message\":\"End user deleted successfully.\",\"end_user_id\":\"u2\",\"deleted\":false}",
                "u3" => "{}",
                "u4" => null,
                _ => string.Empty
            };
            _logic.ToggleSelectAllEndUsers();

            await _logic.DeactivateSelectedEndUsersAsync();

            Assert.That(_transport.Requests.Where(IsPath("user/end-users/delete"))
                    .Select(request => JObject.Parse(RecordingApiTransport.BodyText(request)!).Value<string>("end_user_id")),
                Is.EqualTo(new[] { "u1", "u2", "u3", "u4", "u5" }));
            Assert.That(RequestPaths().Where(path => path.StartsWith("memory/")), Is.Empty,
                "Deactivation must not send memory requests.");

            Dictionary<string, LongTermMemoryRow> items = EndUserItems().ToDictionary(item => item.Id);
            Assert.That(items.Keys, Is.EqualTo(new[] { "u2", "u3", "u4", "u5" }));
            Assert.That(items.Values.All(item => item.IsSelected), Is.True);
            Assert.That(items["u2"].FailureText, Does.Contain("did not confirm the deletion"));
            Assert.That(items["u3"].FailureText, Does.Contain("empty reply"));
            Assert.That(items["u4"].FailureText, Does.Contain("404"));
            Assert.That(items["u5"].FailureText, Does.Contain("empty or unreadable"));
            Assert.That(_logic.EndUserStatus.Text, Does.StartWith("Deactivated 1 of 5 end user(s). 4 failed"));
            Assert.That(_logic.TableTitle, Is.EqualTo("Showing 4 of 4"));
            Assert.That(_logic.CanDeactivateSelected, Is.True, "Failed users can be retried.");
        }

        [Test]
        public async Task Focus_ClickingAnEndUserListsTheirMemoriesWhileCheckboxesOnlySelectForBulkActions()
        {
            await ShowWithEndUsersAsync("u1", "u2");
            _routes["memory/list"] = _ => MemoriesPage(1, false, "m1");
            _logic.SetCharacterIdText(CharacterId);

            _logic.ToggleSelectAllEndUsers();
            Assert.That(_logic.SelectAllEndUsersText, Is.EqualTo("Unselect All"));
            Assert.That(_logic.CanDeactivateSelected, Is.True);
            Assert.That(_logic.CanListMemories, Is.False, "Ticking boxes does not pick an end user.");
            Assert.That(_logic.CanActOnFocusedEndUser, Is.False);
            Assert.That(_logic.MemoryScopeText, Does.Contain("Click an end user"));
            Assert.That(RequestPaths(), Has.No.Member("memory/list"));

            _logic.FocusEndUser("u2");
            await _logic.CurrentOperation;

            Assert.That(_logic.FocusedEndUserId, Is.EqualTo("u2"));
            Assert.That(EndUserItems().Single(item => item.Id == "u2").IsFocused, Is.True);
            Assert.That(EndUserItems().Single(item => item.Id == "u1").IsFocused, Is.False);
            Assert.That(EndUserItems().All(item => item.IsSelected), Is.True, "Focus leaves the bulk selection alone.");
            JObject listBody = JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!);
            Assert.That(listBody.Value<string>("character_id"), Is.EqualTo(CharacterId));
            Assert.That(listBody.Value<string>("end_user_id"), Is.EqualTo("u2"));
            Assert.That(MemoryItems().Single().Id, Is.EqualTo("m1"));
            Assert.That(_logic.MemoryScopeText, Is.EqualTo("What character 00000000 remembers about Player u2."));
            Assert.That(_logic.CanActOnFocusedEndUser, Is.True, "Deactivate and Forget act on the focused end user.");

            _logic.SetCharacterIdText("not-a-character-id");
            int listRequests = RequestPaths().Count(path => path == "memory/list");
            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;
            Assert.That(_logic.CanListMemories, Is.False);
            Assert.That(_logic.MemoryScopeText, Does.Contain("Pick a character"));
            Assert.That(RequestPaths().Count(path => path == "memory/list"), Is.EqualTo(listRequests));
        }

        [Test]
        public async Task Focus_PickingAnotherEndUserWhileMemoriesLoadDropsTheOldReplyAndListsTheNewOne()
        {
            await ShowWithEndUsersAsync("u1", "u2");
            _logic.SetCharacterIdText(CharacterId);
            bool switched = false;
            _routes["memory/list"] = body =>
            {
                string endUserId = body.Value<string>("end_user_id");
                if (!switched)
                {
                    // The click on u2 lands while u1's memories are still loading.
                    switched = true;
                    _logic.FocusEndUser("u2");
                }

                return MemoriesPage(1, false, "memory-of-" + endUserId);
            };

            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;

            Assert.That(_transport.Requests.Where(IsPath("memory/list"))
                    .Select(request => JObject.Parse(RecordingApiTransport.BodyText(request)!).Value<string>("end_user_id")),
                Is.EqualTo(new[] { "u1", "u2" }));
            Assert.That(_logic.FocusedEndUserId, Is.EqualTo("u2"));
            Assert.That(MemoryItems().Select(item => item.Id), Is.EqualTo(new[] { "memory-of-u2" }));
            Assert.That(_logic.MemoryScopeText, Does.Contain("Player u2"));
        }

        [Test]
        public async Task Focus_DeactivatingTheFocusedEndUserSendsOnlyThatUserAndClearsFocus()
        {
            await ShowWithEndUsersAsync("u1", "u2");
            _routes["user/end-users/delete"] = body =>
                $"{{\"end_user_id\":\"{body.Value<string>("end_user_id")}\",\"deleted\":true}}";
            _logic.SetEndUserSelected("u1", true);
            _logic.FocusEndUser("u2");
            await _logic.CurrentOperation;

            await _logic.DeactivateFocusedEndUserAsync();

            Assert.That(_transport.Requests.Where(IsPath("user/end-users/delete"))
                    .Select(request => JObject.Parse(RecordingApiTransport.BodyText(request)!).Value<string>("end_user_id")),
                Is.EqualTo(new[] { "u2" }));
            Assert.That(_logic.FocusedEndUserId, Is.Null);
            Assert.That(EndUserItems().Select(item => item.Id), Is.EqualTo(new[] { "u1" }));
            Assert.That(_logic.EndUserStatus.Text, Does.Contain("Their memories were not deleted"));
        }

        [Test]
        public async Task Search_ChangingTheFilterClearsTheSelectionAndSelectAllPicksOnlyShownRows()
        {
            await ShowWithEndUsersAsync("u1", "u2", "abc");
            _routes["user/end-users/delete"] = body =>
                $"{{\"end_user_id\":\"{body.Value<string>("end_user_id")}\",\"deleted\":true}}";
            _logic.ToggleSelectAllEndUsers();
            Assert.That(EndUserItems().All(item => item.IsSelected), Is.True);

            _logic.SetSearchText("player u");
            Assert.That(EndUserItems().Select(item => item.Id), Is.EqualTo(new[] { "u1", "u2" }));
            Assert.That(EndUserItems().Any(item => item.IsSelected), Is.False, "A new filter starts with nothing selected.");
            Assert.That(_logic.CanDeactivateSelected, Is.False);

            _logic.ToggleSelectAllEndUsers();
            Assert.That(_logic.SelectAllEndUsersText, Is.EqualTo("Unselect All"));
            await _logic.DeactivateSelectedEndUsersAsync();

            Assert.That(_transport.Requests.Where(IsPath("user/end-users/delete"))
                    .Select(request => JObject.Parse(RecordingApiTransport.BodyText(request)!).Value<string>("end_user_id")),
                Is.EqualTo(new[] { "u1", "u2" }), "The hidden row is never deactivated.");
        }

        [Test]
        public async Task EndUsers_LoadMoreFollowsTheCursorAndShowsLoadedAgainstTotal()
        {
            _routes["user/end-users/list"] = body => body.Value<string>("cursor") == "cursor-2"
                ? EndUsersPage(3, null, "u3")
                : EndUsersPage(3, "cursor-2", "u1", "u2");
            await ShowAsync();

            Assert.That(_logic.TableTitle, Is.EqualTo("Showing 2 of 3"));
            Assert.That(_logic.HasMoreEndUsers, Is.True);
            Assert.That(_logic.CanLoadMoreEndUsers, Is.True);
            _logic.SetEndUserSelected("u1", true);

            await _logic.LoadMoreEndUsersAsync();

            JObject secondPage = JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!);
            Assert.That(secondPage.Value<string>("cursor"), Is.EqualTo("cursor-2"));
            Assert.That(secondPage.Value<int>("limit"), Is.EqualTo(LongTermMemoryLogic.EndUserPageSize));
            Assert.That(_logic.TableTitle, Is.EqualTo("Showing 3 of 3"));
            Assert.That(_logic.HasMoreEndUsers, Is.False);
            Assert.That(EndUserItems().Single(item => item.Id == "u1").IsSelected, Is.True,
                "Selection survives loading another page.");
        }

        [Test]
        public async Task Character_DropdownListsSceneCharactersThenOtherAndShowsTheirSettingsReadOnly()
        {
            _sceneCharacters.Add(new LongTermMemorySceneCharacter(CharacterId, "Guide", null));
            _sceneCharacters.Add(new LongTermMemorySceneCharacter("22222222-0000-4000-8000-000000000044", "Shopkeeper", null));
            _routes["character/get"] = body => body.Value<string>("charID") switch
            {
                CharacterId => "{\"memory_settings\":{\"enabled\":true,\"end_user_mode\":\"optional\"}}",
                _ => "{\"memory_settings\":{\"enabled\":false}}"
            };
            _routes["user/end-users/list"] = _ => EndUsersPage(0, null);

            await ShowAsync();
            await _logic.SettingsOperation;

            Assert.That(_logic.CharacterChoices,
                Is.EqualTo(new[] { "Guide (00000000)", "Shopkeeper (22222222)", LongTermMemoryLogic.OtherCharacterChoice }));
            Assert.That(CharacterChoice(), Is.EqualTo("Guide (00000000)"), "The first scene character is chosen.");
            Assert.That(_logic.ChosenCharacterId, Is.EqualTo(CharacterId));
            Assert.That(_logic.ShowsCharacterIdField, Is.False);
            Assert.That(_logic.CharacterSettingsText, Is.EqualTo("Memory on · End-user ID optional"));

            _logic.SelectCharacter("22222222-0000-4000-8000-000000000044");
            await _logic.SettingsOperation;
            Assert.That(CharacterChoice(), Is.EqualTo("Shopkeeper (22222222)"));
            Assert.That(_logic.CharacterSettingsText, Is.EqualTo(LongTermMemoryLogic.MemoryOffText));

            _logic.SelectCharacter(OtherCharacterId);
            await _logic.SettingsOperation;
            Assert.That(CharacterChoice(), Is.EqualTo(LongTermMemoryLogic.OtherCharacterChoice));
            Assert.That(_logic.CharacterIdText, Is.EqualTo(OtherCharacterId));
            Assert.That(_logic.ShowsCharacterIdField, Is.True);
            Assert.That(_logic.ChosenCharacterId, Is.EqualTo(OtherCharacterId));

            Assert.That(RequestPaths(), Has.No.Member("character/update"), "The panel never changes memory settings.");
        }

        [Test]
        public async Task Character_SettingsTheKeyCannotReadSayWhyInPlainWords()
        {
            _routes["character/get"] = body => body.Value<string>("charID") == CharacterId ? Forbidden : null;
            _routes["user/end-users/list"] = _ => EndUsersPage(0, null);
            await ShowAsync();

            _logic.SelectCharacter(CharacterId);
            await _logic.SettingsOperation;
            Assert.That(_logic.CharacterSettingsText, Is.EqualTo(ConvaiMemorySettingsAuthoring.NotEditableError));

            _logic.SelectCharacter(OtherCharacterId);
            await _logic.SettingsOperation;
            Assert.That(_logic.CharacterSettingsText, Is.EqualTo(ConvaiMemorySettingsAuthoring.NotEditableError));
        }

        [Test]
        public async Task Search_FiltersLoadedEndUsersAndFindsAnExactIdWhenNothingMatches()
        {
            await ShowWithEndUsersAsync("u1", "abc");
            _routes["user/end-users/get"] = body => body.Value<string>("end_user_id") == "player-77"
                ? "{\"end_user_id\":\"player-77\",\"end_user_metadata\":{\"name\":\"Jordan\"}}"
                : null;

            _logic.SetSearchText("PLAYER U1");
            Assert.That(EndUserItems().Select(item => item.Id), Is.EqualTo(new[] { "u1" }));
            Assert.That(_logic.ShowsFindExact, Is.True,
                "A partial match still offers the exact lookup.");

            _logic.SetSearchText(" u1 ");
            Assert.That(_logic.ShowsFindExact, Is.False,
                "A loaded ID equal to the search needs no lookup.");

            _logic.SetSearchText("player-77");
            Assert.That(EndUserItems(), Is.Empty);
            Assert.That(_logic.ShowsFindExact, Is.True);

            await _logic.FindExactEndUserAsync();
            Assert.That(JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!).Value<string>("end_user_id"), Is.EqualTo("player-77"));
            Assert.That(EndUserItems().Select(item => item.Id), Is.EqualTo(new[] { "player-77" }));
            Assert.That(_logic.FocusedEndUserId, Is.EqualTo("player-77"));

            _logic.SetSearchText("nobody");
            await _logic.FindExactEndUserAsync();
            Assert.That(_logic.EndUserStatus.Text, Is.EqualTo("No active end user has this ID."));
        }

        [Test]
        public async Task Badges_MarkTheEditorsOwnEndUserAndTheCurrentPlayer()
        {
            _editorEndUserId = "u1";
            _playerEndUserId = "u2";

            await ShowWithEndUsersAsync("u1", "u2", "u3");

            Dictionary<string, LongTermMemoryRow> items = EndUserItems().ToDictionary(item => item.Id);
            Assert.That(items["u1"].Badges, Is.EqualTo(new[] { LongTermMemoryLogic.ThisEditorBadge }));
            Assert.That(items["u2"].Badges, Is.EqualTo(new[] { LongTermMemoryLogic.CurrentPlayerBadge }));
            Assert.That(items["u3"].Badges, Is.Empty);
        }

        [Test]
        public void EditorEndUserId_ReadingItNeverCreatesTheKey()
        {
            const string key = Convai.Runtime.Identity.DeviceEndUserIdProvider.FallbackIdKey;
            bool hadKey = UnityEngine.PlayerPrefs.HasKey(key);
            string savedId = UnityEngine.PlayerPrefs.GetString(key, string.Empty);
            UnityEngine.PlayerPrefs.DeleteKey(key);
            try
            {
                Assert.That(ConvaiEditorRest.ReadEditorEndUserId(), Is.Empty);
                Assert.That(UnityEngine.PlayerPrefs.HasKey(key), Is.False);
            }
            finally
            {
                if (hadKey)
                    UnityEngine.PlayerPrefs.SetString(key, savedId);
                else
                    UnityEngine.PlayerPrefs.DeleteKey(key);
            }
        }

        [Test]
        public async Task AddMemory_StoresTheTrimmedTextThenListsTheFirstPage()
        {
            await ShowWithEndUsersAsync("u1");
            _routes["memory/add"] = _ => "{\"memories\":[{\"id\":\"m9\",\"event\":\"ADD\",\"memory\":\"Likes jazz\"}]}";
            _routes["memory/list"] = _ => MemoriesPage(1, false, "m9");
            _logic.SetCharacterIdText(CharacterId);
            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;
            _logic.AddMemoryText = "  Likes jazz  ";

            await _logic.AddMemoryAsync();

            JObject addBody = JObject.Parse(RecordingApiTransport.BodyText(_transport.Requests.Last(IsPath("memory/add")))!);
            Assert.That(addBody.Value<string>("character_id"), Is.EqualTo(CharacterId));
            Assert.That(addBody.Value<string>("end_user_id"), Is.EqualTo("u1"));
            Assert.That(addBody["memories"]!.Values<string>(), Is.EqualTo(new[] { "Likes jazz" }));
            Assert.That(RequestPaths().Last(), Is.EqualTo("memory/list"));
            Assert.That(_logic.MemoryStatus.Text, Does.StartWith("The API stored 1 memory record(s)."));
            Assert.That(_logic.AddMemoryText, Is.Empty);
            Assert.That(MemoryItems().Single().Id, Is.EqualTo("m9"));
        }

        [Test]
        public async Task Memories_A403SaysTheAccountDoesNotOwnTheCharacterAndStopsOfferingToAdd()
        {
            await ShowWithEndUsersAsync("u1");
            Assert.That(_logic.HasMemoryScope, Is.False, "Nothing to act on yet.");
            _routes["memory/list"] = _ => Forbidden;
            _logic.SetCharacterIdText(CharacterId);
            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;

            Assert.That(_logic.HasMemoryScope, Is.True);
            Assert.That(_logic.MemoryStatus.Text, Does.EndWith(LongTermMemoryLogic.CharacterNotOwnedText));
            Assert.That(_logic.ShowsMemoryPager, Is.False);
            Assert.That(_logic.CanAddMemory, Is.False, "Adding would get the same 403.");

            _routes["memory/list"] = _ => MemoriesPage(30, true, "m1");
            await _logic.ListMemoriesAsync(1);
            Assert.That(_logic.MemoryStatus.Text, Is.Empty, "Success needs no status line.");
            Assert.That(_logic.ShowsMemoryPager, Is.True);
            Assert.That(_logic.CanAddMemory, Is.True, "A later successful list lifts the block.");
        }

        [Test]
        public async Task Memories_PageThroughAndDeleteSelected_KeepUnconfirmedDeletionsAsFailedItems()
        {
            await ShowWithEndUsersAsync("u1");
            _routes["memory/list"] = body => body.Value<int>("page") == 1
                ? MemoriesPage(3, true, "m1", "m2")
                : MemoriesPage(3, false, "m3");
            _routes["memory/delete"] = body => body.Value<string>("memory_id") == "m1"
                ? "{\"message\":\"Memory deleted successfully.\",\"memory_id\":\"m1\",\"deleted\":true}"
                : "{\"memory_id\":\"m2\",\"deleted\":false}";
            _logic.SetCharacterIdText(CharacterId);
            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;

            JObject listBody = JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!);
            Assert.That(listBody.Value<string>("character_id"), Is.EqualTo(CharacterId));
            Assert.That(listBody.Value<string>("end_user_id"), Is.EqualTo("u1"));
            Assert.That(listBody.Value<int>("page_size"), Is.EqualTo(LongTermMemoryLogic.MemoryPageSize));
            Assert.That(_logic.MemoryPageText, Is.EqualTo("Page 1 · 2 shown · 3 total"));
            Assert.That(_logic.CanShowPreviousMemoryPage, Is.False);
            Assert.That(_logic.CanShowNextMemoryPage, Is.True);

            await _logic.ListMemoriesAsync(2);
            Assert.That(_logic.MemoryPageText, Is.EqualTo("Page 2 · 1 shown · 3 total"));
            Assert.That(_logic.CanShowPreviousMemoryPage, Is.True);
            Assert.That(_logic.CanShowNextMemoryPage, Is.False);

            await _logic.ListMemoriesAsync(1);
            _logic.ToggleSelectAllMemories();
            await _logic.DeleteSelectedMemoriesAsync();

            var confirmation = _confirmations.Single();
            Assert.That(confirmation.Title, Is.EqualTo("Delete Memories?"));
            Assert.That(confirmation.Ok, Is.EqualTo("Delete"));
            Assert.That(confirmation.Message, Does.Contain(CharacterId).And.Contain("end user u1"));
            AssertNoOverclaim(confirmation.Message);
            Assert.That(RequestPaths(), Has.No.Member("user/end-users/delete"));
            Assert.That(RequestPaths(), Has.No.Member("memory/delete-all"));

            LongTermMemoryRow remaining = MemoryItems().Single();
            Assert.That(remaining.Id, Is.EqualTo("m2"));
            Assert.That(remaining.IsSelected, Is.True);
            Assert.That(remaining.FailureText, Does.Contain("did not confirm the deletion"));
            Assert.That(_logic.MemoryStatus.Text, Does.Contain("1 of 2 memory record(s). 1 failed"));
            Assert.That(_logic.MemoryPageText, Is.EqualTo("Page 1 · 1 shown · 2 total"));
        }

        [Test]
        public async Task DeleteAll_IsRecordedAsPendingAndEachCheckReportsWhatTheApiStillLists()
        {
            await ShowWithEndUsersAsync("u1");
            _routes["memory/delete-all"] = _ =>
                "{\"message\":\"Memory deletion in progress. This may take some time.\"," +
                $"\"character_id\":\"{CharacterId}\",\"end_user_id\":\"u1\"}}";
            int stillListed = 2;
            _routes["memory/list"] = _ => stillListed == 0 ? MemoriesPage(0, false) : MemoriesPage(stillListed, true, "m1");
            _logic.SetCharacterIdText(CharacterId);
            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;

            await _logic.RequestDeleteAllMemoriesAsync();

            var confirmation = _confirmations.Single();
            Assert.That(confirmation.Title, Is.EqualTo("Request Memory Deletion?"));
            Assert.That(confirmation.Ok, Is.EqualTo("Request Deletion"));
            Assert.That(confirmation.Message, Does.Contain("asynchronously"));
            Assert.That(confirmation.Message, Does.Contain("covers only this character and end user"));
            AssertNoOverclaim(confirmation.Message);
            Assert.That(JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!).Properties().Select(p => p.Name),
                Is.EquivalentTo(new[] { "character_id", "end_user_id" }));

            PendingMemoryDeletion pending = _logic.PendingDeletions.Single();
            Assert.That(pending.CharacterId, Is.EqualTo(CharacterId));
            Assert.That(pending.EndUserId, Is.EqualTo("u1"));
            Assert.That(pending.IsForget, Is.False);
            Assert.That(pending.RequestResult, Does.StartWith("Accepted.").And.Contain("Memory deletion in progress"));
            Assert.That(pending.LastCheck, Is.Null);
            Assert.That(_logic.MemoryStatus.Text, Does.Not.Contain("deleted"));
            AssertNoOverclaim(_logic.MemoryStatus.Text);

            await _logic.CheckPendingDeletionAsync(pending);
            JObject checkBody = JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!);
            Assert.That(checkBody.Value<int>("page"), Is.EqualTo(1));
            Assert.That(checkBody.Value<string>("end_user_id"), Is.EqualTo("u1"));
            Assert.That(pending.LastCheck, Does.Contain("still listed 2 memory record(s)"));

            stillListed = 0;
            await _logic.CheckPendingDeletionAsync(pending);
            Assert.That(pending.LastCheck, Does.Contain("listed no memories for this character and end user"));
            Assert.That(pending.CanDeactivate, Is.False, "Only Forget offers deactivation.");
            AssertNoOverclaim(pending.LastCheck);
            Assert.That(RequestPaths(), Has.No.Member("user/end-users/delete"));
        }

        [Test]
        public async Task DeleteAll_CancelSendsNothingAndAnEmptyReplyIsPendingWithUnknownStatus()
        {
            await ShowWithEndUsersAsync("u1");
            _routes["memory/delete-all"] = _ => "{}";
            _routes["memory/list"] = _ => MemoriesPage(0, false);
            _logic.SetCharacterIdText(CharacterId);
            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;

            _confirmResult = false;
            await _logic.RequestDeleteAllMemoriesAsync();
            Assert.That(RequestPaths(), Has.No.Member("memory/delete-all"));
            Assert.That(_logic.PendingDeletions, Is.Empty);

            _confirmResult = true;
            await _logic.RequestDeleteAllMemoriesAsync();

            Assert.That(_logic.PendingDeletions.Single().RequestResult,
                Is.EqualTo("Status unknown: the API returned an empty reply."));
        }

        [Test]
        public async Task Forget_RequestsDeletionWithEveryOwnedCharacterAndKeepsTheEndUserActive()
        {
            await ShowWithEndUsersAsync("u1", "u2");
            _routes["character/list"] = _ => OwnedCharacters("c1", "c2", "c3", "c4");
            _routes["memory/delete-all"] = body => body.Value<string>("character_id") switch
            {
                "c1" => "{\"message\":\"Memory deletion in progress.\",\"character_id\":\"c1\",\"end_user_id\":\"u1\"}",
                "c2" => null,
                "c3" => Forbidden,
                _ => ServerError
            };
            int stillListed = 2;
            _routes["memory/list"] = _ => stillListed == 0 ? MemoriesPage(0, false) : MemoriesPage(stillListed, true, "m1");
            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;

            _confirmResult = false;
            await _logic.ForgetFocusedEndUserAsync();
            Assert.That(RequestPaths(), Has.No.Member("character/list"), "Cancelling the confirmation sends nothing.");

            _confirmResult = true;
            await _logic.ForgetFocusedEndUserAsync();

            var confirmation = _confirmations.Last();
            Assert.That(confirmation.Title, Is.EqualTo("Forget End User?"));
            Assert.That(confirmation.Message, Does.Contain("every character you own"));
            AssertNoOverclaim(confirmation.Message);
            Assert.That(_transport.Requests.Where(IsPath("memory/delete-all"))
                    .Select(request => JObject.Parse(RecordingApiTransport.BodyText(request)!).Value<string>("character_id")),
                Is.EqualTo(new[] { "c1", "c2", "c3", "c4" }));
            Assert.That(RequestPaths(), Has.No.Member("user/end-users/delete"), "The end user stays active.");
            Assert.That(EndUserItems().Select(item => item.Id), Does.Contain("u1"));

            PendingMemoryDeletion pending = _logic.PendingDeletions.Single();
            Assert.That(pending.IsForget, Is.True);
            Assert.That(pending.EndUserId, Is.EqualTo("u1"));
            Assert.That(pending.CharacterIds, Is.EqualTo(new[] { "c1" }));
            Assert.That(pending.RequestResult, Does.StartWith("Deletion requested with 1 of 4 character(s) you own.")
                .And.Contain("1 returned 404 (no memories found for this end user)")
                .And.Contain("1 skipped").And.Contain("1 failed")
                .And.Contain("Deactivation is not offered"));
            Assert.That(pending.FailedRequests, Is.EqualTo(1));
            Assert.That(pending.SkippedRequests, Is.EqualTo(1));
            Assert.That(pending.CancelledRequests, Is.EqualTo(0));
            AssertNoOverclaim(pending.RequestResult);
            AssertNoOverclaim(_logic.ForgetStatus.Text);

            await _logic.CheckPendingDeletionAsync(pending);
            Assert.That(pending.LastCheck, Does.Contain("still listed memories with 1 of 1 character(s)"));
            Assert.That(pending.CanDeactivate, Is.False);

            stillListed = 0;
            await _logic.CheckPendingDeletionAsync(pending);
            Assert.That(pending.LastCheck, Does.Contain("listed no memories with the 1 character(s) checked"));
            Assert.That(pending.CanDeactivate, Is.False,
                "c4's request failed, so deactivating would leave its memories unreachable.");
            Assert.That(_logic.PendingDeletions.Where(request => request.CanDeactivate), Is.Empty);
        }

        [Test]
        public async Task Forget_OffersDeactivationOnlyWhenEveryCharacterWasCoveredAndChecksEmpty()
        {
            await ShowWithEndUsersAsync("u1");
            _routes["character/list"] = _ => OwnedCharacters("c1", "c2", "c3");
            _routes["memory/delete-all"] = body => body.Value<string>("character_id") == "c3"
                ? null
                : "{\"message\":\"Memory deletion in progress.\"}";
            int stillListed = 1;
            _routes["memory/list"] = _ => stillListed == 0 ? MemoriesPage(0, false) : MemoriesPage(stillListed, false, "m1");
            _routes["user/end-users/delete"] = _ => "{\"end_user_id\":\"u1\",\"deleted\":true}";
            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;

            await _logic.ForgetFocusedEndUserAsync();
            PendingMemoryDeletion pending = _logic.PendingDeletions.Single();
            Assert.That(pending.CharacterIds, Is.EqualTo(new[] { "c1", "c2" }));
            Assert.That(pending.RequestResult, Does.Not.Contain("Deactivation is not offered"));

            await _logic.CheckPendingDeletionAsync(pending);
            Assert.That(pending.CanDeactivate, Is.False, "Memories are still listed.");

            stillListed = 0;
            await _logic.CheckPendingDeletionAsync(pending);
            Assert.That(pending.CanDeactivate, Is.True);
            Assert.That(_logic.PendingDeletions.Count(request => request.CanDeactivate), Is.EqualTo(1));

            await _logic.DeactivateAfterForgetAsync(pending);
            Assert.That(_transport.Requests.Where(IsPath("user/end-users/delete"))
                .Select(request => JObject.Parse(RecordingApiTransport.BodyText(request)!).Value<string>("end_user_id")), Is.EqualTo(new[] { "u1" }));
            Assert.That(pending.Deactivated, Is.True);
            Assert.That(pending.CanDeactivate, Is.False);
        }

        [Test]
        public async Task Forget_WhenEveryCharacterAnswers404NothingIsCheckedAndDeactivationIsNotOffered()
        {
            await ShowWithEndUsersAsync("u1");
            _routes["character/list"] = _ => OwnedCharacters("c1", "c2");
            _routes["memory/delete-all"] = _ => null;
            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;

            await _logic.ForgetFocusedEndUserAsync();
            PendingMemoryDeletion pending = _logic.PendingDeletions.Single();
            Assert.That(pending.CharacterIds, Is.Empty);
            Assert.That(pending.RequestResult, Does.Contain("2 returned 404"));

            await _logic.CheckPendingDeletionAsync(pending);
            Assert.That(pending.CanDeactivate, Is.False);
        }

        [Test]
        public async Task Forget_CancelStopsBetweenCharacters()
        {
            await ShowWithEndUsersAsync("u1");
            _routes["character/list"] = _ => OwnedCharacters("c1", "c2", "c3");
            _routes["memory/delete-all"] = _ =>
            {
                _logic.CancelForget();
                return "{\"message\":\"Memory deletion in progress.\"}";
            };
            _logic.FocusEndUser("u1");
            await _logic.CurrentOperation;

            await _logic.ForgetFocusedEndUserAsync();

            Assert.That(RequestPaths().Count(path => path == "memory/delete-all"), Is.EqualTo(1));
            PendingMemoryDeletion pending = _logic.PendingDeletions.Single();
            Assert.That(pending.CharacterIds, Is.EqualTo(new[] { "c1" }),
                "The request sent before Cancel is not aborted, so it is counted and checked.");
            Assert.That(pending.CancelledRequests, Is.EqualTo(2));
            Assert.That(pending.RequestResult, Does.Contain("Cancelled after 1 of 3."));
            Assert.That(_logic.IsForgetting, Is.False);

            _routes["memory/list"] = _ => MemoriesPage(0, false);
            await _logic.CheckPendingDeletionAsync(pending);
            Assert.That(pending.CanDeactivate, Is.False, "Two owned characters were never asked.");
        }

        [Test]
        public async Task DeepLink_OnAFreshOpenChoosesTheCharacterFindsTheEndUserAndListsTheirMemories()
        {
            _routes["user/end-users/list"] = _ => EndUsersPage(1, null, "u1");
            _routes["user/end-users/get"] = _ => "{\"end_user_id\":\"u9\",\"end_user_metadata\":{\"name\":\"Jordan\"}}";
            _routes["memory/list"] = _ => MemoriesPage(1, false, "m1");
            ConvaiLongTermMemorySection.RequestScope(CharacterId, "u9");

            _logic.SetSectionVisible(true);
            _logic.ApplyPendingScope();
            await _logic.CurrentOperation;

            Assert.That(ConvaiLongTermMemorySection.PendingScope, Is.Null, "The scope is applied once.");
            Assert.That(_logic.ChosenCharacterId, Is.EqualTo(CharacterId));
            Assert.That(_logic.FocusedEndUserId, Is.EqualTo("u9"));
            Assert.That(EndUserItems().Select(item => item.Id), Is.EqualTo(new[] { "u9", "u1" }));
            Assert.That(EndUserItems().First().IsFocused, Is.True);
            JObject listBody = JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!);
            Assert.That(_transport.LastRequest.Uri.AbsolutePath, Does.EndWith("memory/list"));
            Assert.That(listBody.Value<string>("end_user_id"), Is.EqualTo("u9"));
            Assert.That(listBody.Value<string>("character_id"), Is.EqualTo(CharacterId));
            Assert.That(MemoryItems().Single().Id, Is.EqualTo("m1"));

            await _logic.RefreshEndUsersAsync();
            Assert.That(EndUserItems().Select(item => item.Id), Is.EqualTo(new[] { "u9", "u1" }),
                "A refresh keeps the focused end user even though page 1 doesn't list them.");
            Assert.That(_logic.FocusedEndUserId, Is.EqualTo("u9"));
            Assert.That(JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!).Value<string>("end_user_id"), Is.EqualTo("u9"));
        }

        [Test]
        public async Task DeepLink_WhileTheSectionIsAlreadyVisibleAppliesTheScopeAtOnce()
        {
            await ShowWithEndUsersAsync("u1", "u2");
            _routes["memory/list"] = _ => MemoriesPage(1, false, "m1");

            ConvaiLongTermMemorySection.RequestScope(CharacterId, "u2");
            await _logic.CurrentOperation;

            Assert.That(ConvaiLongTermMemorySection.PendingScope, Is.Null);
            Assert.That(_logic.FocusedEndUserId, Is.EqualTo("u2"));
            Assert.That(RequestPaths(), Has.No.Member("user/end-users/get"), "A loaded end user is not fetched again.");
            Assert.That(JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!).Value<string>("end_user_id"), Is.EqualTo("u2"));
        }

        private async Task ShowWithEndUsersAsync(params string[] endUserIds)
        {
            _routes["user/end-users/list"] = _ => EndUsersPage(endUserIds.Length, null, endUserIds);
            await ShowAsync();
            Assert.That(EndUserItems().Select(item => item.Id), Is.EqualTo(endUserIds));
        }

        private async Task ShowAsync()
        {
            _logic.SetSectionVisible(true);
            await _logic.CurrentOperation;
        }

        private ConvaiApiResponse Respond(ConvaiApiRequest request)
        {
            string path = request.Uri.AbsolutePath.TrimStart('/');
            if (!_routes.TryGetValue(path, out Func<JObject, string> route))
                return RecordingApiTransport.Reply(request, "{}", (int)HttpStatusCode.InternalServerError);

            string reply = route(JObject.Parse(RecordingApiTransport.BodyText(request) ?? "{}"));
            return reply switch
            {
                null => RecordingApiTransport.Reply(request, "{\"ERROR\":\"not found\"}", (int)HttpStatusCode.NotFound),
                Forbidden => RecordingApiTransport.Reply(request, "{\"ERROR\":\"forbidden\"}", (int)HttpStatusCode.Forbidden),
                ServerError => RecordingApiTransport.Reply(request, "{\"ERROR\":\"x\"}", (int)HttpStatusCode.InternalServerError),
                _ => RecordingApiTransport.Reply(request, reply)
            };
        }

        private static string EndUsersPage(int total, string nextCursor, params string[] endUserIds) =>
            new JObject
            {
                ["end_users"] = new JArray(endUserIds.Select(id => new JObject
                {
                    ["end_user_id"] = id,
                    ["end_user_metadata"] = new JObject { ["name"] = "Player " + id }
                })),
                ["total_count"] = total,
                ["next_cursor"] = nextCursor,
                ["has_more"] = nextCursor != null
            }.ToString();

        private static string MemoriesPage(int total, bool hasMore, params string[] memoryIds) =>
            new JObject
            {
                ["memories"] = new JArray(memoryIds.Select(id => new JObject { ["id"] = id, ["memory"] = "Memory " + id })),
                ["total_count"] = total,
                ["has_more"] = hasMore
            }.ToString();

        private static string OwnedCharacters(params string[] characterIds) =>
            new JObject
            {
                ["characters"] = new JArray(characterIds.Select(id => new JObject
                {
                    ["character_id"] = id,
                    ["character_name"] = "Character " + id
                }))
            }.ToString();

        private LongTermMemoryRow[] EndUserItems() => _logic.EndUserRows.ToArray();

        private LongTermMemoryRow[] MemoryItems() => _logic.MemoryRows.ToArray();

        private string CharacterChoice() => _logic.CharacterChoices[_logic.CharacterChoiceIndex];

        private string[] RequestPaths() =>
            _transport.Requests.Select(request => request.Uri.AbsolutePath.TrimStart('/')).ToArray();

        private static Func<ConvaiApiRequest, bool> IsPath(string path) =>
            request => request.Uri.AbsolutePath.TrimStart('/') == path;

        private static void AssertNoOverclaim(string text)
        {
            foreach (string word in OverclaimingWords)
                Assert.That(text, Does.Not.Contain(word).IgnoreCase, $"UI text must not claim more than the API reported: {text}");
        }
    }
}
