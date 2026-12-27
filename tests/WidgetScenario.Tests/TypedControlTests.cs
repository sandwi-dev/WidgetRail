using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.WidgetScenario.Tests;

[TestClass]
public sealed class TypedControlTests
{
    private sealed class Editor : Widget
    {
        internal bool Modal;
        internal string Text = "", Choice = "";
        internal double Value;
        public override WidgetView Render()
        {
            var view = new WidgetView(UI.Stack("panel",
                UI.TextEntry(Text, "Title", title => Text = title, "field", 8),
                UI.SensitiveTextEntry("Secret", "secret.commit", "secret", 8),
                UI.Slider(Value, 0, 100, 5, value => Value = value, "level", "Level"),
                UI.TextEntry("", "Busy", "busy", "busy").Disabled(true),
                UI.Select("Quality", [new("raw", "Original", "use-original", true),
                    new("good", "High", "use-high"), new("off", "Disabled", "skip", IsDisabled: true),
                    new("wait", "Loading", "later", IsBusy: true)], "quality"),
                UI.Select("Speed", [("slow", "Slow"), ("fast", "Fast")], "slow", id => Choice += id, "speed")),
                "field");
            return Modal ? view.WithModal(new WidgetModal("dialog", "Edit",
                UI.TextEntry("", "Edit", value => Text = value, "edit"), "edit", "close")) : view;
        }

        public override ValueTask OnActionAsync(WidgetActionEvent input, CancellationToken token = default)
        {
            if (input.ActionId == "use-high" && input.FocusedElementId == "quality") Choice = "high";
            if (input.ActionId == "secret.commit" && input.CommittedText == "demo") Text += "!";
            return ValueTask.CompletedTask;
        }
    }

    private static WidgetRail.WidgetSdk.WidgetScenario Start(Editor widget) =>
        new WidgetRail.WidgetSdk.WidgetScenario("edit", new(widget, new WidgetTestHostServicesBuilder().Build())).Activate();

    [TestMethod]
    public async Task TypedInputsUseRenderedActionsAndWaitForTheQueue()
    {
        var widget = new Editor();
        var result = await Start(widget).EnterText("name", "field", "Lake")
            .EnterText("key", "secret", "demo").SelectOption("change", "quality", "good")
            .SelectOption("second", "speed", "fast").SetSlider("progress", "level", 65)
            .WaitForActions("applied").RunAsync();
        Assert.IsTrue(result.Passed, result.Steps.Last().Message);
        Assert.AreEqual("Lake!", widget.Text);
        Assert.AreEqual("highfast", widget.Choice);
        Assert.AreEqual(65d, widget.Value);
        var modal = new Editor { Modal = true };
        Assert.IsTrue((await Start(modal).EnterText("name", "edit", "Modal").WaitForActions("done").RunAsync()).Passed);
        Assert.AreEqual("Modal", modal.Text);
    }

    [TestMethod]
    public async Task InvalidEditsFailAtTheirStepAndRedactValues()
    {
        foreach (var action in new[] { "missing", "wrong-kind", "busy", "option", "off", "wait", "step", "range", "nan", "secret", "modal" })
        {
            var widget = new Editor { Modal = action == "modal" };
            var scenario = Start(widget);
            var result = await (action switch
            {
                "option" or "off" or "wait" => scenario.SelectOption("bad", "quality", action),
                "step" => scenario.SetSlider("bad", "level", 2),
                "range" => scenario.SetSlider("bad", "level", 105),
                "nan" => scenario.SetSlider("bad", "level", double.NaN),
                "secret" => scenario.EnterText("bad", "secret", "sensitive-value"),
                "wrong-kind" => scenario.EnterText("bad", "level", "text"),
                "modal" => scenario.EnterText("bad", "field", "hidden"),
                _ => scenario.EnterText("bad", action, "text")
            }).RunAsync();
            Assert.IsFalse(result.Passed, action);
            Assert.AreEqual("bad", result.Steps.Last().StepId, action);
            Assert.AreEqual("semantic_mismatch", result.Steps.Last().Code, action);
            Assert.IsFalse(result.Steps.Last().Message!.Contains("sensitive-value", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public async Task RejectsReplacedFrame()
    {
        var editor = new Editor();
        await WidgetTestHost.SetLifecycleStateAsync(editor, WidgetLifecycleState.Interactive);
        try
        {
            var old = editor.RenderSnapshot("test", 1);
            editor.RenderSnapshot("test", 2);
            Assert.Throws<ArgumentException>(() => WidgetTestHost.EnterText(editor, old, "field", "old"));
        }
        finally { await WidgetTestHost.DestroyAsync(editor); }
    }
}
