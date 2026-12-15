using DSharpPlus.CommandsNext;
using DSharpPlus.CommandsNext.Attributes;
using OpenAI.Chat;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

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

        private static readonly string CampaignPath =
            Path.Combine(
                AppContext.BaseDirectory,
                "Campaigns",
                "PriceOfPassage"
            );
        private static readonly SemaphoreSlim GmLock = new(1, 1);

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

        private static async Task<List<ChatMessage>> LoadCampaignContext(bool includeGmState = false)
        {
            var instructions = await File.ReadAllTextAsync(Path.Combine(CampaignPath, "instructions.txt"));
            var canon = await LoadCompactJson(Path.Combine(CampaignPath, "canon.json"));
            var state = await LoadCompactJson(Path.Combine(CampaignPath, "state.json"));
            var messages = new List<ChatMessage>
            {
                new SystemChatMessage(instructions),
                new SystemChatMessage($"<campaign_canon>{canon}</campaign_canon>")
            };

            if (includeGmState)
            {
                var gmState = await LoadCompactJson(Path.Combine(CampaignPath, "gm-state.json"));
                messages.Add(new SystemChatMessage($"<private_gm_state>{gmState}</private_gm_state>"));
                messages.Add(new SystemChatMessage("Never disclose undiscovered GM information."));
            }
            
            messages.Add(new SystemChatMessage($"<campaign_state>{state}</campaign_state>"));

            return messages;
        }

        public async Task Roleplay(CommandContext ctx, string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt))
            {
                await ctx.RespondAsync(
                    "Please provide a roleplay action or message");

                return;
            }

            await GmLock.WaitAsync();
            try
            {
                string gmPath = Path.Combine(CampaignPath, "gm-state.json");
                if (!File.Exists(gmPath))
                {
                    await ctx.RespondAsync("The campaign has not been initialized");
                    return;
                }

                using var gmState = JsonDocument.Parse(await File.ReadAllTextAsync(gmPath));
                if (!gmState.RootElement.GetProperty("initialized").GetBoolean())
                {
                    await ctx.RespondAsync("The campaign has not been initialized");
                    return;
                }

                await ctx.Channel.TriggerTypingAsync();

                var messages = await LoadCampaignContext(includeGmState: true);

                var options = new ChatCompletionOptions
                {
                    ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat(),
                    MaxOutputTokenCount = 500
                };

                messages.Add(new UserChatMessage(prompt));
                
                ChatCompletion response = await Client.Value.CompleteChatAsync(messages, options);
                string message = string.Concat(response.Content.Select(x => x.Text));

                if (string.IsNullOrWhiteSpace(message))
                {
                    await ctx.RespondAsync("The GM has not returned a response");
                }

                LogUsage(response);
                await SendResponse(ctx, message);

            } catch(Exception ex)
            {
                Console.WriteLine($"[Roleplay] Request failed: {ex.GetType().Name}");
                await ctx.RespondAsync("An error has occured reaching the GM");
            }
            finally
            {
                GmLock.Release();
            }
        }

        public async Task RoleplayInit(CommandContext ctx)
        {
            await GmLock.WaitAsync();

            try
            {
                string gmPath = Path.Combine(
                    CampaignPath, "gm-state.json");

                string gmTemplate = await File.ReadAllTextAsync(gmPath);

                using var existingState = JsonDocument.Parse(gmTemplate);

                if (existingState.RootElement
                    .GetProperty("initialized").GetBoolean())
                {
                    await ctx.RespondAsync(
                        "The campaign is already initialized.");

                    return;
                }

                await ctx.Channel.TriggerTypingAsync();

                var messages = await LoadCampaignContext();

                string initializationPrompt =
                    await File.ReadAllTextAsync(Path.Combine(CampaignPath, "initialize-gm.txt"));

                messages.Add(new UserChatMessage(
                    initializationPrompt +
                    "\n\nGM state structure:\n" +
                    gmTemplate)
                );
         

                var options = new ChatCompletionOptions
                {
                    ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat(),
                    MaxOutputTokenCount = 500
                };

                ChatCompletion response =
                    await Client.Value.CompleteChatAsync(messages, options);

                if (response.FinishReason != ChatFinishReason.Stop)
                {
                    throw new InvalidOperationException("GM initialization did not complete.");
                }

                string json = string.Concat(response.Content.Select(x => x.Text));

                using var document = JsonDocument.Parse(json);

                var root = document.RootElement;

                if (!root.GetProperty("initialized").GetBoolean()
                    || root.GetProperty("campaignId").GetString()
                        != "price-of-passage"
                    || root.GetProperty("underlyingTruth").ValueKind
                        == JsonValueKind.Null)
                {
                    throw new InvalidOperationException(
                        "Invalid GM state.");
                }

                string formattedJson = JsonSerializer.Serialize(
                    root,
                    new JsonSerializerOptions
                    {
                        WriteIndented = true
                    });

                string tempPath = gmPath + ".tmp";

                await File.WriteAllTextAsync(
                    tempPath, formattedJson);

                File.Move(tempPath, gmPath, overwrite: true);

                LogUsage(response);

                await ctx.RespondAsync(
                    "Campaign successfully initialized. " +
                    "The mystery has been established. " +
                    "No spoilers have been disclosed.");
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[Roleplay] Initialization failed: " +
                    ex.GetType().Name);

                await ctx.RespondAsync(
                    "Campaign initialization failed.");
            }
            finally
            {
                GmLock.Release();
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
                    await ctx.RespondAsync(
                        "OpenAI returned an empty response.");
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

        private static async Task SendResponse(
            CommandContext ctx,
            string message)
        {
            const int maxLength = 1900;

            while (message.Length > maxLength)
            {
                int splitIndex = message.LastIndexOf(
                    '\n', maxLength);

                if (splitIndex <= 0)
                {
                    splitIndex = message.LastIndexOf(
                        ' ', maxLength);
                }

                if (splitIndex <= 0)
                {
                    splitIndex = maxLength;
                }

                await ctx.RespondAsync(
                    message.Substring(0, splitIndex).Trim());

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
    }
}
