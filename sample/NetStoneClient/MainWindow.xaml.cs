using MdXaml;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol.Transport;
using ModelContextProtocol.Protocol.Types;
using OpenAI;
using OpenAI.Chat;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;

namespace NetStoneClient
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private string _apiKey = "";
        private string _model = Environment.GetEnvironmentVariable("OPENAI_MODEL") ?? "gpt-6.2-sol";
        private IChatClient? _chatClient;
        private List<Microsoft.Extensions.AI.ChatMessage> _messages = new List<Microsoft.Extensions.AI.ChatMessage>();
        private IList<McpClientTool>? _tools;
        public MainWindow()
        {
            InitializeComponent();
            Loaded += MainWindow_Loaded;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            await InitializeMCP();
        }

        private async Task InitializeMCP()
        {
            AddUIMessage(ChatRole.System, "🕐 初始化中，請稍候...");

            var projectPath = Environment.GetEnvironmentVariable("NETSTONE_PROJECT_PATH");
            if (string.IsNullOrWhiteSpace(projectPath))
            {
                var candidates = new[]
                {
                    System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "../../../../../src/NetStoneMCP.csproj")),
                    System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "../../src/NetStoneMCP.csproj")),
                    System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "src/NetStoneMCP.csproj"))
                };
                projectPath = candidates.FirstOrDefault(System.IO.File.Exists) ?? candidates[0];
            }

            var clientTransport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "NetStoneMCP",
                Command = "dotnet",
                Arguments = ["run", "--project", projectPath, "--no-build"],
            });

            var client = await McpClientFactory.CreateAsync(clientTransport);

            _tools = await client.ListToolsAsync();

            _apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? string.Empty;

            if (string.IsNullOrEmpty(_apiKey))
            {
                MessageBox.Show("API Key is Empty!", "Info");
                return;
            }

            // ponytail: Responses API — gpt-5.6-sol+ rejects function tools + reasoning on /v1/chat/completions
#pragma warning disable OPENAI001
            _chatClient = new OpenAIClient(_apiKey).GetOpenAIResponseClient(_model).AsIChatClient()
                                .AsBuilder().UseFunctionInvocation().Build();

            _messages.Add(new(ChatRole.System, "請使用繁體中文回答所有問題。"));
            _messages.Add(new(ChatRole.System, "公司是指公會。"));
            _messages.Add(new(ChatRole.System, "Link shell是指通訊貝。"));
            _messages.Add(new(ChatRole.System, "「灰機」是指「灰機Wiki」(Huiji Wiki)。當使用者提到「用灰機查」、「查灰機」或查詢 FF14 相關攻略、設定、任務等資料時，請調用 search_huiji_wiki 等灰機工具。"));
            _messages.Add(new(ChatRole.System, "當使用者詢問「漢化」、「最新的漢化」、「FFXIV漢化」、「中文化」或補丁下載時，請調用 get_ffxiv_latest_chn_text_patch 工具獲取最新版本與下載連結。"));

            AddUIMessage(ChatRole.System, "歡迎使用本工具！這是一個結合 NetStone 的自然語言 MCP 伺服器，可用來查詢《Final Fantasy XIV》的角色與世界資料。");
        }

        private void SubmitButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(InputBox.Text))
            {
                SubmitMessage();
            }
            else
            {
                MessageBox.Show("請輸入問題!", "Info");
            }
        }

        private async void SubmitMessage()
        {
            if (_chatClient == null)
            {
                MessageBox.Show("請確認 API Key 是否設定並成功初始化！", "提示");
                return;
            }

            string userMessage = InputBox.Text.Trim();

            _messages.Add(new(ChatRole.User, userMessage));
            AddUIMessage(ChatRole.User, userMessage);
            InputBox.Clear();
            SubmitButton.IsEnabled = false;

            AddUIMessage(ChatRole.Assistant, "思考中...");

            bool isFirst = true;
            string aiMessage = string.Empty;

            await foreach (var update in _chatClient.GetStreamingResponseAsync(_messages, new() { Tools = [.. (_tools ?? [])] }))
            {
                aiMessage += update.Text;

                if (isFirst)
                {
                    ChatPanel.Children.RemoveAt(ChatPanel.Children.Count - 1); // 移除 "思考中..."
                    AddUIMessage(ChatRole.Assistant, aiMessage);
                    isFirst = false;
                }
                else
                {
                    UpdateLastUIMessage(aiMessage);
                }
            }

            _messages.Add(new(ChatRole.Assistant, aiMessage));
            ScrollViewer.ScrollToEnd();
            SubmitButton.IsEnabled = true;
        }


        private void InputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(InputBox.Text))
            {
                SubmitMessage();
            }
        }

        private void UpdateLastUIMessage(string newText)
        {
            if (ChatPanel.Children.Count > 0 &&
        ChatPanel.Children[^1] is Border lastBubble &&
        lastBubble.Child is MarkdownScrollViewer viewer)
            {
                viewer.Markdown = newText;
            }
        }

        private void AddUIMessage(ChatRole sender, string message, bool isLast = false)
        {
            var viewer = new MarkdownScrollViewer
            {
                Markdown = message,
                Margin = new Thickness(0),
                Background = Brushes.Transparent,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                IsHitTestVisible = true
            };

            var bubble = new Border
            {
                Background = sender == ChatRole.User ? Brushes.LightBlue : Brushes.LightGray,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10),
                Margin = new Thickness(5),
                MaxWidth = 400,
                HorizontalAlignment = sender == ChatRole.User ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Child = viewer
            };

            ChatPanel.Children.Add(bubble);
        }
    }
}