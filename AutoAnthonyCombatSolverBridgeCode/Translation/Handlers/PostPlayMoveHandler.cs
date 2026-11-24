using MegaCrit.Sts2.Core.Entities.Cards;

namespace AutoAnthonyCombatSolverBridge.Translation.Handlers;

public sealed class PostPlayMoveHandler : IOperationHandler
{
    public string Describe => "执行时请求回手或置于抽牌堆顶";

    public string? ValidateSupport(OperationShape shape)
    {
        var spec = shape.Spec;
        return PostPlayMoveResolver.UsesDeferredMoves
            && spec.Opcode is "template_self_action" or "template_independent_action"
            && spec.Variant is "r_returnthistohand" or "r_putthisondraw"
            && spec.Target == "self" && spec.SourceZone == "none" && spec.DestinationZone == "none"
            && spec.CardFilter == "any" ? null : "出牌后移动形状未适配";
    }

    public void Execute(OperationExecutionContext context) => PostPlayMoveResolver.Request(context,
        context.Shape.Spec.Variant == "r_returnthistohand" ? PileType.Hand : PileType.Draw);
}
