namespace CadToCode.Models.Dtos;

public class OperationResultDto
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public string Operation { get; set; } = string.Empty;
    public int FileId { get; set; }
    public bool IsVerified { get; set; }
    public List<string> Columns { get; set; } = new();
    public List<List<string>> Rows { get; set; } = new();
    public List<OperationCheckDto> Checks { get; set; } = new();
    public List<string> Warnings { get; set; } = new();

    public static OperationResultDto Failed(string message) => new() { Success = false, ErrorMessage = message };
}

public class OperationCheckDto
{
    public string Name { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public string Detail { get; set; } = string.Empty;
}
