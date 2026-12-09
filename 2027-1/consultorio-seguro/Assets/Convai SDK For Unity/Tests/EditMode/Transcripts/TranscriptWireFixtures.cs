namespace Convai.Tests.EditMode.Transcripts
{
    /// <summary>
    ///     Raw transcript packets in the shapes the Convai backend sends today, with artificial content.
    ///     Pipecat-standard messages travel at the top level; Convai messages travel inside a
    ///     <c>server-message</c>. Protocol v2 shapes add <c>logical_turn_id</c> and <c>output_id</c>.
    /// </summary>
    internal static class TranscriptWireFixtures
    {
        // The agent participant sends every packet, including the player's transcripts.
        internal const string AgentParticipant = "participant-1";
        internal const string TypedText = "Tell me about the lighthouse.";
        internal const string TypedSubmissionId = "6f1c2e0b9d4a4b7e8a3c5d2f1e0a9b8c";
        internal const string ServerResponseId = "cs-1:r1";

        // Text inside messages the SDK does not read yet; no log may contain it.
        internal const string UnreadContent = "beacon";

        // user-transcription: interims while the player speaks, then the final.
        internal const string UserInterimV1 =
            "{\"label\":\"rtvi-ai\",\"type\":\"user-transcription\",\"data\":{\"text\":\"alpha\"," +
            "\"user_id\":\"PA_player\",\"timestamp\":\"2026-10-08T12:00:00.000+00:00\",\"final\":false}}";

        internal const string UserFinalV1 =
            "{\"label\":\"rtvi-ai\",\"type\":\"user-transcription\",\"data\":{\"text\":\"alpha bravo\"," +
            "\"user_id\":\"PA_player\",\"timestamp\":\"2026-10-08T12:00:01.000+00:00\",\"final\":true}}";

        internal const string UserInterimV2 =
            "{\"label\":\"rtvi-ai\",\"type\":\"user-transcription\",\"data\":{\"text\":\"alpha\"," +
            "\"user_id\":\"PA_player\",\"timestamp\":\"2026-10-08T12:00:00.000+00:00\",\"final\":false," +
            "\"logical_turn_id\":\"turn-v2-1\"}}";

        internal const string UserFinalV2 =
            "{\"label\":\"rtvi-ai\",\"type\":\"user-transcription\",\"data\":{\"text\":\"alpha bravo\"," +
            "\"user_id\":\"PA_player\",\"timestamp\":\"2026-10-08T12:00:01.000+00:00\",\"final\":true," +
            "\"logical_turn_id\":\"turn-v2-1\"}}";

        // final-user-transcription for speech: the processed text with speaker fields and no id.
        internal const string VoiceFinalV1 =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"final-user-transcription\"," +
            "\"text\":\"Alpha bravo.\",\"speaker_id\":\"speaker-1\",\"speaker_name\":\"Test Player\"," +
            "\"participant_id\":\"PA_player\"}}";

        internal const string VoiceFinalV2 =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"final-user-transcription\"," +
            "\"text\":\"Alpha bravo.\",\"speaker_id\":\"speaker-1\",\"speaker_name\":\"Test Player\"," +
            "\"participant_id\":\"PA_player\",\"logical_turn_id\":\"turn-v2-1\"}}";

        // OpenAI Realtime's voice final (services/llm/openai_realtime.py): the model dumped on its own, outside a
        // server-message, with its fields beside type.
        internal const string RealtimeVoiceFinalTopLevel =
            "{\"type\":\"final-user-transcription\",\"text\":\"Alpha bravo.\",\"logical_turn_id\":\"turn-v2-1\"}";

        // Standard pipeline typed echo: a final user-transcription and a final-user-transcription, neither
        // carrying the submission's id.
        internal const string StandardTypedEchoTranscription =
            "{\"label\":\"rtvi-ai\",\"type\":\"user-transcription\",\"data\":{\"text\":\"" + TypedText + "\"," +
            "\"user_id\":\"PA_player\",\"timestamp\":\"2026-10-08T12:00:02.000+00:00\",\"final\":true}}";

        internal const string StandardTypedEchoFinal =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"final-user-transcription\"," +
            "\"text\":\"" + TypedText + "\",\"speaker_id\":\"speaker-1\",\"speaker_name\":\"Test Player\"," +
            "\"participant_id\":\"PA_player\"}}";

        // Realtime typed echo (OpenAI Realtime, Gemini Live): the submission's id comes back as message_id, and
        // protocol v2 sets logical_turn_id to the same value.
        internal const string RealtimeTypedEchoV1 =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"final-user-transcription\"," +
            "\"text\":\"" + TypedText + "\",\"participant_id\":\"PA_player\"," +
            "\"message_id\":\"" + TypedSubmissionId + "\"}}";

        internal const string RealtimeTypedEchoV2 =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"final-user-transcription\"," +
            "\"text\":\"" + TypedText + "\",\"participant_id\":\"PA_player\"," +
            "\"message_id\":\"" + TypedSubmissionId + "\",\"logical_turn_id\":\"" + TypedSubmissionId + "\"}}";

        internal const string BotLlmStarted = "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-started\"}";
        internal const string BotLlmStopped = "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-stopped\"}";
        internal const string BotStartedSpeaking = "{\"label\":\"rtvi-ai\",\"type\":\"bot-started-speaking\"}";
        internal const string BotStoppedSpeaking = "{\"label\":\"rtvi-ai\",\"type\":\"bot-stopped-speaking\"}";

        // One reply's bot-llm-text deltas, with a repeated delta and a whitespace-only delta.
        internal static readonly string[] ReplyDeltaTexts = { "The lamp", " turns", "!", "!", "\n\n", "Ahoy." };

        internal static readonly string[] ReplyLlmTextV1 =
        {
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"The lamp\"}}",
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\" turns\"}}",
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"!\"}}",
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"!\"}}",
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"\\n\\n\"}}",
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"Ahoy.\"}}"
        };

        internal static readonly string[] ReplyLlmTextV2 =
        {
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"The lamp\"," +
            "\"logical_turn_id\":\"turn-v2-1\",\"output_id\":\"out_7f3a\"}}",
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\" turns\"," +
            "\"logical_turn_id\":\"turn-v2-1\",\"output_id\":\"out_7f3a\"}}",
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"!\"," +
            "\"logical_turn_id\":\"turn-v2-1\",\"output_id\":\"out_7f3a\"}}",
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"!\"," +
            "\"logical_turn_id\":\"turn-v2-1\",\"output_id\":\"out_7f3a\"}}",
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"\\n\\n\"," +
            "\"logical_turn_id\":\"turn-v2-1\",\"output_id\":\"out_7f3a\"}}",
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"Ahoy.\"," +
            "\"logical_turn_id\":\"turn-v2-1\",\"output_id\":\"out_7f3a\"}}"
        };

        // A reply whose sentence end makes the server repeat its text as bot-transcription.
        internal const string KeeperLlmTextStart =
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"The keeper\"}}";

        internal const string KeeperLlmTextEnd =
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\" waves.\"}}";

        internal const string KeeperBotTranscription =
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-transcription\",\"data\":{\"text\":\"The keeper waves.\"}}";

        internal const string LampLlmText =
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"The lamp turns.\"}}";

        // bot-output for a voice with word timings: the segment as it is queued, then once per spoken word.
        internal const string BotOutputNew =
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-output\",\"data\":{\"text\":\"The lamp turns.\",\"spoken\":false," +
            "\"will_be_spoken\":true,\"aggregated_by\":\"sentence\",\"segment_id\":2340,\"spoken_status\":\"new\"," +
            "\"spoken_progress\":{\"accumulated_text\":\"\",\"remaining_text\":\"The lamp turns.\"}}}";

        internal const string BotOutputInProgress =
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-output\",\"data\":{\"text\":\"The lamp turns.\"," +
            "\"will_be_spoken\":true,\"aggregated_by\":\"sentence\",\"segment_id\":2340," +
            "\"spoken_status\":\"in-progress\"," +
            "\"spoken_progress\":{\"accumulated_text\":\"The lamp\",\"remaining_text\":\" turns.\"}}}";

        internal const string BotOutputCompleted =
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-output\",\"data\":{\"text\":\"The lamp turns.\"," +
            "\"will_be_spoken\":true,\"aggregated_by\":\"sentence\",\"segment_id\":2340," +
            "\"spoken_status\":\"completed\"," +
            "\"spoken_progress\":{\"accumulated_text\":\"The lamp turns.\",\"remaining_text\":\"\"}}}";

        // A segment that bypasses speech: no status and no progress.
        internal const string BotOutputNotSpoken =
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-output\",\"data\":{\"text\":\"Shown only.\",\"spoken\":false," +
            "\"will_be_spoken\":false,\"aggregated_by\":\"sentence\",\"segment_id\":2341}}";

        // bot-turn-completed inside server-message: was_interrupted always, was_aborted and error_reason only
        // when aborted, response_id optional.
        internal const string TurnCompleted =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"bot-turn-completed\"," +
            "\"was_interrupted\":false,\"response_id\":\"" + ServerResponseId + "\"}}";

        internal const string TurnCompletedWithoutId =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"bot-turn-completed\"," +
            "\"was_interrupted\":false}}";

        internal const string TurnInterrupted =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"bot-turn-completed\"," +
            "\"was_interrupted\":true,\"response_id\":\"" + ServerResponseId + "\"}}";

        internal const string TurnInterruptedWithoutId =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"bot-turn-completed\"," +
            "\"was_interrupted\":true}}";

        internal const string TurnAborted =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"bot-turn-completed\"," +
            "\"was_interrupted\":false,\"was_aborted\":true,\"error_reason\":\"audio_delivery_failed\"," +
            "\"response_id\":\"" + ServerResponseId + "\"}}";

        internal const string TurnAbortedWithoutId =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"bot-turn-completed\"," +
            "\"was_interrupted\":false,\"was_aborted\":true,\"error_reason\":\"audio_delivery_failed\"}}";

        internal const string TurnInterruptedAndAborted =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"bot-turn-completed\"," +
            "\"was_interrupted\":true,\"was_aborted\":true,\"error_reason\":\"audio_delivery_failed\"," +
            "\"response_id\":\"" + ServerResponseId + "\"}}";

        internal const string TurnInterruptedAndAbortedWithoutId =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"bot-turn-completed\"," +
            "\"was_interrupted\":true,\"was_aborted\":true,\"error_reason\":\"audio_delivery_failed\"}}";

        internal const string SessionEndingIdle =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"session-ending\"," +
            "\"reason\":\"idle_timeout\",\"reconnectable\":true}}";

        // Sent once per output in protocol v2, wrapped or at the top level.
        internal const string ModelOutputWrapped =
            "{\"label\":\"rtvi-ai\",\"type\":\"server-message\",\"data\":{\"type\":\"model-output\",\"version\":2," +
            "\"output_id\":\"out_7f3a\",\"logical_turn_id\":\"turn-v2-1\",\"format\":\"text\"," +
            "\"raw\":\"The " + UnreadContent + " turns.\",\"items\":[{\"type\":\"message\",\"role\":\"assistant\"," +
            "\"channel\":\"final\",\"content\":\"The " + UnreadContent + " turns.\"}],\"final\":true}}";

        internal const string ModelOutputTopLevel =
            "{\"label\":\"rtvi-ai\",\"type\":\"model-output\",\"data\":{\"version\":2," +
            "\"output_id\":\"out_7f3a\",\"logical_turn_id\":\"turn-v2-1\",\"format\":\"text\"," +
            "\"raw\":\"The " + UnreadContent + " turns.\",\"items\":[{\"type\":\"message\",\"role\":\"assistant\"," +
            "\"channel\":\"final\",\"content\":\"The " + UnreadContent + " turns.\"}],\"final\":true}}";

        internal const string BotLlmTextRaw =
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text-raw\",\"data\":{\"text\":\"The " + UnreadContent + "\"," +
            "\"logical_turn_id\":\"turn-v2-1\",\"output_id\":\"out_7f3a\"}}";

        // Pipecat's text sent to speech; the server does not send it to this client.
        internal const string BotTtsText =
            "{\"label\":\"rtvi-ai\",\"type\":\"bot-tts-text\",\"data\":{\"text\":\"The " + UnreadContent + " turns.\"}}";
    }
}
