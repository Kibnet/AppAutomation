using System.Diagnostics;

namespace AppAutomation.Abstractions;

internal enum RecorderRunStage { Preparation = 1, WindowBinding, Execution, Detach }

// Protocol data only. Neither exception text nor UI values are safe to send to the Recorder.
internal sealed record RecorderRunFailure(RecorderRunStage Stage, string? ExceptionType = null,
    string? Member = null, string? File = null, int Line = 0, string? Operation = null, string? Control = null,
    long? TimeoutMs = null, UiControlResolutionFailure? Resolution = null)
{
    internal static RecorderRunFailure Capture(RecorderRunStage stage, Exception error)
    {
        UiFailureContext? context = null;
        UiControlResolutionFailure? resolution = null;
        var chain = new Stack<Exception>();
        for (var current = error; current is not null; current = current.InnerException)
        {
            if (current is UiOperationException ui) context ??= ui.FailureContext;
            if (current is UiControlResolutionException control) resolution ??= control.Failure;
            chain.Push(current);
        }

        var operation = KnownOperation(context?.OperationName);
        var failure = new RecorderRunFailure(stage, Identifier(chain.Peek().GetType().Name),
            Operation: operation, Control: operation is null ? null : Identifier(context?.ControlPropertyName),
            TimeoutMs: context is null ? null : (long)context.Timeout.TotalMilliseconds, Resolution: resolution);
        try
        {
            // An inner exception constructed as the cause (but never thrown) has no stack of its own.
            var frames = chain.SelectMany(exception => new StackTrace(exception, true).GetFrames()).ToArray();
            var frame = frames.FirstOrDefault(f => f.GetFileLineNumber() > 0 &&
                SourceFile(Path.GetFileName(f.GetFileName())) != null) ?? frames.FirstOrDefault();
            if (frame is null) return failure;
            return failure with
            {
                Member = Identifier(frame.GetMethod()?.Name),
                File = SourceFile(Path.GetFileName(frame.GetFileName())),
                Line = frame.GetFileLineNumber()
            };
        }
        catch (Exception) { return failure; } // Missing or unreadable symbols must not hide the failure.
    }

    // Validate the received metadata again. Messages come from a fixed vocabulary, not the child process.
    internal string Describe()
    {
        var type = Identifier(ExceptionType);
        var message = Resolution switch
        {
            UiControlResolutionFailure.NotFound => "Контрол не найден.",
            UiControlResolutionFailure.Detached => "Контрол больше не доступен.",
            UiControlResolutionFailure.Ambiguous => "Найдено несколько контролов.",
            UiControlResolutionFailure.TypeMismatch => "Тип контрола не соответствует ожидаемому.",
            _ => type switch
            {
                nameof(TimeoutException) => "Истекло время ожидания.",
                nameof(UnauthorizedAccessException) => "Отказано в доступе.",
                nameof(FileNotFoundException) => "Файл не найден.",
                nameof(InvalidDataException) => "Данные не прошли проверку.",
                nameof(NullReferenceException) => "Объект не инициализирован.",
                nameof(InvalidOperationException) => "Операция недоступна в текущем состоянии.",
                nameof(FormatException) => "Неверный формат данных.",
                nameof(ArgumentException) => "Недопустимый аргумент.",
                "PointerInterferenceException" => "Потерян контроль над вводом.",
                _ when Stage == RecorderRunStage.Preparation => "Не удалось подготовить запуск.",
                _ when Stage == RecorderRunStage.WindowBinding => "Не удалось привязаться к окну.",
                _ when Stage == RecorderRunStage.Detach => "Не подтверждено завершение подключения.",
                _ => "Выполнение не подтверждено."
            }
        };
        var parts = new List<string> { $"Stage={Stage}", message };
        if (type is not null) parts.Add($"Exception={type}");
        if (Identifier(Member) is { } member) parts.Add($"At={member}");
        if (SourceFile(File) is { } file && Line > 0) parts.Add($"Source={file}:{Line}");
        if (KnownOperation(Operation) is { } operation)
        {
            parts.Add($"Operation={operation}");
            if (Identifier(Control) is { } control) parts.Add($"Control={control}");
        }
        if (TimeoutMs is >= 0) parts.Add($"TimeoutMs={TimeoutMs}");
        return string.Join(" ", parts);
    }

    private static string? KnownOperation(string? value) =>
        Identifier(value) is { } name && typeof(UiPageExtensions).GetMember(name).Length != 0 ? name : null;

    private static string? Identifier(string? value) =>
        value is { Length: > 0 and <= 160 } && value.All(c => char.IsLetterOrDigit(c) || c == '_') ? value : null;

    private static string? SourceFile(string? value) =>
        value is { Length: > 3 and <= 200 } && value.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
        value.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '-') ? value : null;
}
