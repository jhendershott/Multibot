using DSharpPlus.CommandsNext;
using DSharpPlus.CommandsNext.Attributes;
using multicorp_bot.Models;
using multicorp_bot.Services;
using OpenAI.Chat;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json.Nodes;

namespace multicorp_bot.Controllers
{
    public class RoleplayController : BaseCommandModule
    {
        private static readonly string Model =
            Environment.GetEnvironmentVariable("OPENAI_MODEL")
            ?? "gpt-5.1";

        private static readonly Lazy<ChatClient> Client = new(() =>
            new ChatClient(
                model: Model,
                apiKey: Environment.GetEnvironmentVariable("OPENAI_API_KEY")
                    ?? throw new InvalidOperationException(
                        "OPENAI_API_KEY is not configured.")
            )
        );
        private static readonly string ProjectRoot = GetProjectRoot();
        private static readonly string CampaignPath =
            Path.Combine(
                ProjectRoot,
                "Campaigns",
                "PriceOfPassage"
            );

        private static readonly string CampaignDataPath =
             Path.Combine(
                 ProjectRoot,
                 "CampaignData",
                 "PriceOfPassage"
             );

        private static readonly SemaphoreSlim GmLock = new(1, 1);
        
        private const int MaxHistoryMessages = 20;

        private static readonly string HistoryPath = Path.Combine(CampaignDataPath, "conversation.json");

        private const string SystemPrompt = @"
            You are a game master for a Star Citizen roleplaying campaign.

            Your responsibilities:
            - Create immersive and believable stories.
            - Remain consistent with established Star Citizen lore.
            - Roleplay non-player characters.
            - Create investigative leads and gameplay objectives.
            - Allow players to make their own decisions.
            - Maintain a distinction between evidence and speculation.

            Your rules:
            - Never speak or make decisions on behalf of player characters.
            - Never reveal undiscovered plot information.
            - Do not invent game mechanics or contracts.
            - Do not break character unless asked.
            - Keep responses concise and suitable for Discord.
        ";

        private static async Task<List<ChatMessage>> LoadCampaignContext(bool includeGmState = false, bool includeResponseFormat = true,
            string? playerInput = null, IEnumerable<RoleplayMessage>? recentHistory = null)
        {
            var instructions = await File.ReadAllTextAsync(Path.Combine(CampaignPath, "instructions.txt"));
            var canon = await LoadCompactJson(Path.Combine(CampaignPath, "canon.json"));
            var state = await LoadCompactJson(Path.Combine(CampaignDataPath, "state.json"));
            var messages = new List<ChatMessage>
            {
                new SystemChatMessage(instructions),
                new SystemChatMessage($"<campaign_canon>{canon}</campaign_canon>")
            };

            if (includeResponseFormat)
            {
                var responseFormat = await File.ReadAllTextAsync(Path.Combine(CampaignPath, "response-format.txt"));
                messages.Add(new SystemChatMessage(responseFormat));
            }

            if (includeGmState)
            {
                var gmEventsPath = Path.Combine(CampaignDataPath, "gm-events.json");
                var gmState = await LoadCompactJson(Path.Combine(CampaignDataPath, "gm-state.json"));
                var gmEvents = await LoadCompactJson(gmEventsPath);
                messages.Add(new SystemChatMessage($"<private_gm_state>{gmState}</private_gm_state>"));
                messages.Add(new SystemChatMessage("Never disclose undiscovered GM information."));
                messages.Add(new SystemChatMessage($"<private_gm_events>{gmEvents}</private_gm_events>"));
            }
            
            messages.Add(new SystemChatMessage($"<campaign_state>{state}</campaign_state>"));
            messages.Add(new SystemChatMessage(
                "Current public state and explicit corrections take precedence over superseded " +
                "conversation history. correctionHistory is an audit log, not current facts: " +
                "original entries are obsolete unless explicitly restored by a later correction. " +
                "Never revive them or undo an approved correction in a normal turn. " +
                "An explicit public correction of a history-only error also takes precedence. " +
                "These corrections do not rewrite unrelated canon or the private mystery."));
            messages.Add(new SystemChatMessage(await UniverseKnowledge.BuildPromptAsync(
                ProjectRoot, playerInput, (recentHistory ?? Enumerable.Empty<RoleplayMessage>())
                    .Where(entry => entry.Role == "user" || entry.Role == "assistant")
                    .Select(entry => entry.Content), state, canon)));

            return messages;
        }

        public async Task Roleplay(CommandContext ctx, string prompt, bool correctionsApproved = false)
        {
            if (!await HasPrompt(ctx, prompt))
            {
                return;
            }


            await GmLock.WaitAsync();

            try
            {
                string gmPath = Path.Combine(
                    CampaignDataPath, "gm-state.json");

                if (!File.Exists(gmPath))
                {
                    await ctx.RespondAsync(
                        "The campaign has not been initialized.");
                    return;
                }

                using var gmState = JsonDocument.Parse(await File.ReadAllTextAsync(gmPath));

                if (!gmState.RootElement.GetProperty("initialized").GetBoolean())
                {
                    await ctx.RespondAsync(
                        "The campaign has not been initialized.");
                    return;
                }

                await ctx.Channel.TriggerTypingAsync();

                // Load conversation history before retrieving relevant geography.
                var history = await LoadConversationHistory();
                var messages = await LoadCampaignContext(includeGmState: !correctionsApproved,
                    playerInput: prompt, recentHistory: history);

                messages.Add(new SystemChatMessage(correctionsApproved
                    ? "AUTHORIZED PUBLIC MEMORY CORRECTION MODE. Correct only the factual error specified " +
                      "by the bot owner. Copy original strings exactly from confirmedEvents or evidence; " +
                      "replace only affected records and preserve their unrelated details and player progress. " +
                      "Use the supplied universe context to verify any named replacement destination. " +
                      "If no suitable verified location is available, explain and ask for a player-confirmed " +
                      "alternative without saving any changes. If the error exists only in conversation " +
                      "history, record an explicit publicEvents correction identifying what is superseded. " +
                      "Reissue affected outstanding objectives as an assignment, retaining completed progress. " +
                      "Do not advance the story, invent discoveries, modify private state or generate new evidence. " +
                      "Return empty newEvidence and privateEvents. Return no corrections or publicEvents if " +
                      "you cannot safely resolve the error."
                    : "NORMAL GAMEPLAY MODE. Return an empty stateCorrections array. " +
                      "Only the dedicated owner-only correction command can replace existing memories."));

                AppendConversationHistory(messages, history);

                // Add current player input
                messages.Add(new UserChatMessage(correctionsApproved ? $"[OOC: correction request] {prompt}" : prompt));

                // Configure JSON response
                var options = new ChatCompletionOptions
                {
                    MaxOutputTokenCount = correctionsApproved ? 6000 : 3000,
                    ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat()
                };

                // Execute request
                ChatCompletion response =
                    await Client.Value.CompleteChatAsync(messages, options);

                LogUsage(response);

                if (response.FinishReason != ChatFinishReason.Stop)
                {
                    await ctx.RespondAsync(
                        "The GM response did not complete.");
                    return;
                }

                string json = string.Concat(response.Content.Select(x => x.Text));

                using var document = JsonDocument.Parse(json);

                foreach (var property in document.RootElement.EnumerateObject())
                {
                    Console.WriteLine(
                        $"[GM JSON] {property.Name}: " +
                        $"{property.Value.ValueKind}");

                    if (property.Value.ValueKind == JsonValueKind.Array)
                    {
                        Console.WriteLine(
                            $"[GM JSON] Array length: " +
                            $"{property.Value.GetArrayLength()}");
                    }
                }

                var gmResponse = JsonSerializer.Deserialize<GmResponse>(json, 
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });

                if(gmResponse == null 
                    || string.IsNullOrWhiteSpace(gmResponse.Narrative)
                    || gmResponse.PublicEvents == null
                    || gmResponse.NewEvidence == null
                    || gmResponse.PrivateEvents == null
                    || gmResponse.StateCorrections == null
                    || !IsValidAssignment(gmResponse.Assignment))
                {
                    await ctx.RespondAsync(
                        "The GM returned an invalid response.");
                    return;
                }

                Console.WriteLine(
                     $"[GM] Public events: {gmResponse.PublicEvents.Count}");

                Console.WriteLine(
                    $"[GM] New evidence: {gmResponse.NewEvidence.Count}");

                Console.WriteLine(
                    $"[GM] Private events: {gmResponse.PrivateEvents.Count}");

                if (!correctionsApproved && gmResponse.StateCorrections.Count > 0)
                {
                    await ctx.RespondAsync("The GM proposed a memory correction outside correction mode. " +
                        "Ask the bot owner to use !rpcorrect. No state was changed.");
                    return;
                }

                if (correctionsApproved)
                {
                    if (gmResponse.NewEvidence.Count > 0 || gmResponse.PrivateEvents.Count > 0)
                    {
                        await ctx.RespondAsync("The correction attempted to add evidence or private events. No state was changed.");
                        return;
                    }

                    if (gmResponse.StateCorrections.Count == 0 &&
                        !gmResponse.PublicEvents.Any(x => !string.IsNullOrWhiteSpace(x)))
                    {
                        await SendResponse(ctx, "No memory changes were saved.\n\n" + FormatGmResponse(gmResponse));
                        return;
                    }
                }

                try
                {
                    await UpdatePublicState(gmResponse, correctionsApproved);
                }
                catch (InvalidDataException) when (correctionsApproved)
                {
                    Console.WriteLine("[RP CORRECT] Correction validation failed; no public state saved.");
                    await ctx.RespondAsync("The correction did not match current public memory or was invalid. " +
                        "No state was changed. Specify the incorrect fact and try again.");
                    return;
                }

                if (!correctionsApproved)
                    await UpdatePrivateState(gmResponse);
                Console.WriteLine("[GM] State updates saved.");
                Console.WriteLine($"[GM] Campaign path: {CampaignPath}");

                string message = FormatGmResponse(gmResponse);
                if (correctionsApproved)
                    message = "**Public memory correction saved.**\n\n" + message;
                Console.WriteLine($"[GM] Assignment: {gmResponse.Assignment?.Title ?? "None"}");
                Console.WriteLine($"[GM] Required objectives: {gmResponse.Assignment?.RequiredObjectives.Count ?? 0}");
                Console.WriteLine($"[GM] Optional objectives: {gmResponse.Assignment?.OptionalObjectives.Count ?? 0}");

                if (string.IsNullOrWhiteSpace(message))
                {
                    await ctx.RespondAsync("The GM returned an empty response.");
                    return;
                }

                // Store the player action
                history.Add(new RoleplayMessage
                {
                    Role = "user",
                    Content = correctionsApproved ? $"[OOC: applied correction request] {prompt}" : prompt,
                    DiscordUserId = ctx.User.Id
                });

                // Store the GM response
                history.Add(new RoleplayMessage
                {
                    Role = "assistant",
                    Content = message
                });

                await SaveConversationHistory(history);

                // Publish the response
                await SendResponse(ctx, message);
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[Roleplay] Request failed: {ex.GetType().Name}");

                await ctx.RespondAsync(
                    "The GM encountered an error.");
            }
            finally
            {
                GmLock.Release();
            }
        }

        public async Task Ooc(CommandContext ctx, string prompt)
        {
            if (!await HasPrompt(ctx, prompt))
            {
                return;
            }

            await GmLock.WaitAsync();
            try
            {
                await ctx.Channel.TriggerTypingAsync();
                var history = await LoadConversationHistory();
                var messages = await LoadCampaignContext(includeGmState: false, includeResponseFormat: false,
                    playerInput: prompt, recentHistory: history);
                messages.Add(new SystemChatMessage(
                    "Answer out of character using only known " +
                    "campaign information and supplied public universe geography. Do not advance the " +
                    "story or invent information. Be concise."));

                var options = new ChatCompletionOptions
                {
                    MaxOutputTokenCount = 500
                };
                messages.Add(new UserChatMessage($"[OOC] {prompt}"));
                ChatCompletion response = await Client.Value.CompleteChatAsync(messages, options);
                string responseText = string.Concat(response.Content.Select(x => x.Text));
                if (string.IsNullOrWhiteSpace(responseText))
                {
                    await ctx.RespondAsync("The GM has not returned a response");
                    return;
                }
                LogUsage(response);
                await SendResponse(ctx, responseText);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Roleplay] OOC request failed: {ex.GetType().Name}");
                await ctx.RespondAsync("An error has occurred reaching the GM.");
            }
            finally
            {
                GmLock.Release();
            }
        }

        private static async Task EnsureCampaignDataExists()
        {
            Console.WriteLine($"[RP INIT] Ensuring runtime directory: {CampaignDataPath}");
            Directory.CreateDirectory(CampaignDataPath);
            Console.WriteLine("[RP INIT] Runtime directory ready.");

            foreach (var filename in new[] { "state", "gm-state" })
            {
                string destination = Path.Combine(CampaignDataPath, filename + ".json");
                if (!File.Exists(destination))
                {
                    string source = Path.Combine(CampaignPath, filename + ".template.json");
                    Console.WriteLine($"[RP INIT] Copying template: {source} -> {destination}; source exists: {File.Exists(source)}");
                    File.Copy(source, destination, overwrite: false);
                    Console.WriteLine($"[RP INIT] Created {destination}");
                }
                else
                {
                    Console.WriteLine($"[RP INIT] Preserving existing {destination}");
                }
            }

            foreach (var filename in new[] { "gm-events.json", "conversation.json" })
            {
                string path = Path.Combine(CampaignDataPath, filename);
                if (!File.Exists(path))
                {
                    Console.WriteLine($"[RP INIT] Creating empty file: {path}");
                    await SaveJson(path, Array.Empty<object>());
                    Console.WriteLine($"[RP INIT] Created {path}");
                }
            }
        }

        public async Task RoleplayInit(CommandContext ctx)
        {
            Console.WriteLine("[RP INIT] Command received; waiting for GM lock.");
            await GmLock.WaitAsync();
            string stage = "bootstrap runtime files";

            try
            {
                Console.WriteLine($"[RP INIT] Project root: {ProjectRoot}");
                Console.WriteLine($"[RP INIT] Campaign source: {CampaignPath}");
                Console.WriteLine($"[RP INIT] Campaign runtime: {CampaignDataPath}");
                await EnsureCampaignDataExists();
                stage = "read and parse GM state";

                string gmPath = Path.Combine(
                    CampaignDataPath, "gm-state.json");

                Console.WriteLine($"[RP INIT] Reading GM state: {gmPath}");
                string gmTemplate = await File.ReadAllTextAsync(gmPath);
                Console.WriteLine($"[RP INIT] GM state read ({gmTemplate.Length} characters).");

                using var existingState = JsonDocument.Parse(gmTemplate);

                if (existingState.RootElement
                    .GetProperty("initialized").GetBoolean())
                {
                    Console.WriteLine("[RP INIT] Campaign already initialized; skipping generation.");
                    await ctx.RespondAsync(
                        "The campaign is already initialized.");

                    return;
                }

                stage = "Discord typing indicator";
                Console.WriteLine($"[RP INIT] {stage}");
                await ctx.Channel.TriggerTypingAsync();
                stage = "load campaign context";
                Console.WriteLine($"[RP INIT] {stage}");

                stage = "read initialization prompt";
                Console.WriteLine($"[RP INIT] {stage}");
                string initializationPrompt =
                    await File.ReadAllTextAsync(Path.Combine(CampaignPath, "initialize-gm.txt"));
                stage = "load campaign context";
                var messages = await LoadCampaignContext(includeResponseFormat: false,
                    playerInput: initializationPrompt);
                Console.WriteLine($"[RP INIT] Loaded {messages.Count} context messages.");

                messages.Add(new UserChatMessage(
                    initializationPrompt +
                    "\n\nGM state structure:\n" +
                    gmTemplate)
                );
         

                var options = new ChatCompletionOptions
                {
                    ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat(),
                    MaxOutputTokenCount = 10000
                };

                stage = "OpenAI initialization request";
                Console.WriteLine($"[RP INIT] Sending request; model: {Model}; max output tokens: {options.MaxOutputTokenCount}");
                ChatCompletion response =
                    await Client.Value.CompleteChatAsync(messages, options);

                Console.WriteLine($"[RP INIT] OpenAI finish reason: {response.FinishReason}");
                LogUsage(response);
                stage = "check OpenAI finish reason";
                if (response.FinishReason != ChatFinishReason.Stop)
                {
                    throw new InvalidOperationException("GM initialization did not complete.");
                }

                string json = string.Concat(response.Content.Select(x => x.Text));

                stage = "parse generated JSON";
                Console.WriteLine($"[RP INIT] Parsing response ({json.Length} characters).");
                using var document = JsonDocument.Parse(json);

                stage = "validate generated GM state";
                var root = document.RootElement;
                Console.WriteLine($"[RP INIT] JSON root kind: {root.ValueKind}");
                if (root.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in root.EnumerateObject())
                        Console.WriteLine($"[RP INIT] JSON property: {property.Name} ({property.Value.ValueKind})");
                }

                if (!root.GetProperty("initialized").GetBoolean()
                    || root.GetProperty("campaignId").GetString()
                        != "price-of-passage"
                    || root.GetProperty("underlyingTruth").ValueKind
                        == JsonValueKind.Null)
                {
                    throw new InvalidOperationException(
                        "Invalid GM state.");
                }

                stage = "serialize validated GM state";
                Console.WriteLine("[RP INIT] GM state validation passed.");
                string formattedJson = JsonSerializer.Serialize(
                    root,
                    new JsonSerializerOptions
                    {
                        WriteIndented = true
                    });

                string tempPath = gmPath + ".tmp";

                stage = "write temporary GM state";
                Console.WriteLine($"[RP INIT] Writing temporary file: {tempPath}");
                await File.WriteAllTextAsync(
                    tempPath, formattedJson);

                stage = "replace GM state";
                File.Move(tempPath, gmPath, overwrite: true);
                Console.WriteLine("[RP INIT] GM state saved successfully.");
                stage = "send Discord confirmation";

                await ctx.RespondAsync(
                    "Campaign successfully initialized. " +
                    "The mystery has been established. " +
                    "No spoilers have been disclosed.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RP INIT] FAILED at stage: {stage}");
                Console.WriteLine($"[RP INIT] Exception type: {ex.GetType().FullName}");
                // JSON/API exception messages can contain private response data.
                if (ex is IOException || ex is UnauthorizedAccessException)
                    Console.WriteLine($"[RP INIT] Error: {ex.Message}");
                else if (ex is JsonException jsonError)
                    Console.WriteLine($"[RP INIT] JSON error at line {jsonError.LineNumber}, byte {jsonError.BytePositionInLine}");
                else if (ex is InvalidOperationException && stage != "OpenAI initialization request")
                    Console.WriteLine($"[RP INIT] Error: {ex.Message}");
                Console.WriteLine($"[RP INIT] Stack trace: {ex.StackTrace}");

                await ctx.RespondAsync(
                    "Campaign initialization failed.");
            }
            finally
            {
                GmLock.Release();
                Console.WriteLine("[RP INIT] GM lock released.");
            }
        }

        public async Task AITest(CommandContext ctx, string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt))
            {
                await ctx.RespondAsync("Please provide a prompt.");
                return;
            }

            try
            {
                await ctx.Channel.TriggerTypingAsync();

                var messages = new List<ChatMessage>
                {
                    new SystemChatMessage(SystemPrompt),
                    new UserChatMessage(prompt)
                };

                ChatCompletion response =
                    await Client.Value.CompleteChatAsync(messages);

                var responseText = new System.Text.StringBuilder();

                foreach (var content in response.Content)
                {
                    responseText.Append(content.Text);
                }

                string message = responseText.ToString();

                if (string.IsNullOrWhiteSpace(message))
                {
                    await ctx.RespondAsync("OpenAI returned an empty response.");
                    return;
                }

                LogUsage(response);

                await SendResponse(ctx, message);
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[Roleplay] OpenAI request failed: {ex.GetType().Name}");

                await ctx.RespondAsync(
                    "An error occurred while communicating with OpenAI.");
            }
        }

        private static async Task<List<RoleplayMessage>>LoadConversationHistory()
        {
            if (!File.Exists(HistoryPath))
            {
                return new List<RoleplayMessage>();
            }

            string json = await LoadCompactJson(HistoryPath);

            return JsonSerializer.Deserialize<List<RoleplayMessage>>(json)
                ?? new List<RoleplayMessage>();
        }

        private static async Task SaveConversationHistory(List<RoleplayMessage> history)
        {
            string json = JsonSerializer.Serialize(
                history,
                new JsonSerializerOptions
                {
                    WriteIndented = true
                });

            string tempPath = HistoryPath + ".tmp";

            await File.WriteAllTextAsync(tempPath, json);

            File.Move(tempPath, HistoryPath, overwrite: true);
        }

        private static void AppendConversationHistory(List<ChatMessage> messages, List<RoleplayMessage> history)
        {
            foreach (var entry in history.TakeLast(MaxHistoryMessages))
            {
                switch (entry.Role)
                {
                    case "user":
                        messages.Add(
                            new UserChatMessage(entry.Content));
                        break;

                    case "assistant":
                        messages.Add(
                            new AssistantChatMessage(entry.Content));
                        break;
                }
            }
        }

        private async Task<bool> HasPrompt(CommandContext ctx, string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt))
            {
                await ctx.RespondAsync(
                    "Please provide a roleplay action or message");

                return false;
            }
            return true;
        }

        private static void LogUsage(ChatCompletion response)
        {
            Console.WriteLine("[Roleplay] OpenAI request completed");
            Console.WriteLine($"[Roleplay] Model: {Model}");

            if (response.Usage != null)
            {
                Console.WriteLine(
                    $"[Roleplay] Input tokens: " +
                    $"{response.Usage.InputTokenCount}");

                Console.WriteLine(
                    $"[Roleplay] Output tokens: " +
                    $"{response.Usage.OutputTokenCount}");

                Console.WriteLine(
                    $"[Roleplay] Total tokens: " +
                    $"{response.Usage.TotalTokenCount}");
                Console.WriteLine(
                    $"[Roleplay] Cached input tokens: " +
                    $"{response.Usage.InputTokenDetails?.CachedTokenCount ?? 0}");
            }
        }

        private static bool IsValidAssignment(GmAssignment? assignment)
        {
            if (assignment == null) return true;
            return !string.IsNullOrWhiteSpace(assignment.Title)
                && assignment.RequiredObjectives != null
                && assignment.RequiredObjectives.Count > 0
                && assignment.RequiredObjectives.All(x => !string.IsNullOrWhiteSpace(x))
                && assignment.OptionalObjectives != null
                && assignment.OptionalObjectives.All(x => !string.IsNullOrWhiteSpace(x))
                && assignment.CompletionRequirements != null
                && assignment.CompletionRequirements.Count > 0
                && assignment.CompletionRequirements.All(x => !string.IsNullOrWhiteSpace(x))
                && !string.IsNullOrWhiteSpace(assignment.ExpectedOutcome)
                && !string.IsNullOrWhiteSpace(assignment.NextStep);
        }

        private static string FormatGmResponse(GmResponse response)
        {
            var message = new StringBuilder(response.Narrative.Trim());
            var assignment = response.Assignment;
            if (assignment == null) return message.ToString();

            message.AppendLine().AppendLine();
            message.AppendLine($"**Assignment: {assignment.Title.Trim()}**");
            void AppendList(string heading, IEnumerable<string> items)
            {
                message.AppendLine().AppendLine($"**{heading}**");
                foreach (var item in items)
                    message.AppendLine($"- {item.Trim()}");
            }
            AppendList("Required Objectives", assignment.RequiredObjectives);
            if (assignment.OptionalObjectives.Count > 0)
                AppendList("Optional Objectives", assignment.OptionalObjectives);
            AppendList("Completion Requirements", assignment.CompletionRequirements);
            message.AppendLine().AppendLine("**Expected Outcome**");
            message.AppendLine(assignment.ExpectedOutcome.Trim());
            message.AppendLine().AppendLine("**Next Step**");
            message.AppendLine(assignment.NextStep.Trim());
            return message.ToString().Trim();
        }

        private static async Task SendResponse(CommandContext ctx, string message)
        {
            const int maxLength = 1900;

            while (message.Length > maxLength)
            {
                int splitIndex = message.LastIndexOf('\n', maxLength);

                if (splitIndex <= 0)
                {
                    splitIndex = message.LastIndexOf(' ', maxLength);
                }

                if (splitIndex <= 0)
                {
                    splitIndex = maxLength;
                }

                await ctx.RespondAsync(message.Substring(0, splitIndex).Trim());

                message = message.Substring(splitIndex).TrimStart();
            }

            if (!string.IsNullOrWhiteSpace(message))
            {
                await ctx.RespondAsync(message);
            }
        }

        private static async Task<string> LoadCompactJson(string path)
        {
            string json = await File.ReadAllTextAsync(path);

            using var document = JsonDocument.Parse(json);

            return JsonSerializer.Serialize(
                document.RootElement,
                new JsonSerializerOptions
                {
                    WriteIndented = false
                });
        }

        private static async Task SaveJson<T>(string path,T value)
        {
            string json = JsonSerializer.Serialize(
                value,
                new JsonSerializerOptions
                {
                    WriteIndented = true
                });

            string tempPath = path + ".tmp";

            await File.WriteAllTextAsync(tempPath, json);

            File.Move(tempPath, path, overwrite: true);
        }

        private static async Task UpdatePublicState(GmResponse response, bool correctionsApproved)
        {
            string path = Path.Combine(CampaignDataPath, "state.json");
            var state = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();

            var updated = CampaignMemory.Apply(state, response.StateCorrections,
                response.PublicEvents, response.NewEvidence, correctionsApproved);
            if (correctionsApproved && JsonNode.DeepEquals(state, updated))
                throw new InvalidDataException("No public memory change was produced.");
            await SaveJson(path, updated);
        }

        private static async Task UpdatePrivateState(GmResponse response)
        {
            if (response.PrivateEvents.Count == 0)
                return;

            string path = Path.Combine(CampaignDataPath, "gm-events.json");

            var events = File.Exists(path)
                ? JsonSerializer.Deserialize<List<string>>(
                    await File.ReadAllTextAsync(path))
                    ?? new List<string>()
                : new List<string>();

            foreach (string entry in response.PrivateEvents)
            {
                if (!string.IsNullOrWhiteSpace(entry)
                    && !events.Contains(entry))
                {
                    events.Add(entry);
                }
            }

            await SaveJson(path, events);
        }

        private static string GetProjectRoot()
        {
            var directory = new DirectoryInfo(
                AppContext.BaseDirectory);

            while (directory != null)
            {
                if (File.Exists(Path.Combine(
                    directory.FullName,
                    "multicorp-bot.csproj")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            // Published applications do not include the project file.
            return AppContext.BaseDirectory;
        }
    }
}
