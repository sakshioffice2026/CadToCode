using CadToCode.Models.Dtos;
using netDxf;

namespace CadToCode.Business.Interfaces;

public interface IPartDrawingTemplate
{
    string DrawingCode { get; }

    string Title { get; }

    IReadOnlyList<string> RequiredSizeKeys { get; }

    DxfDocument Build(
        FabricationPartInput input,
        FabricationRuleSet rules,
        FabricationTitleBlock titleBlock);
}