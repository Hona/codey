namespace OpenCode.Companion.Features.Chat;

internal enum ChatRole
{
    User,
    Assistant,
    System,
}

internal sealed record ChatMessage(ChatRole Role, string Text);
