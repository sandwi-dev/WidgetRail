using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.OverlayFrontend.WinUI.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using static WidgetRail.OverlayFrontend.WinUI.Input.GuardedKeyboardChord;
namespace WinUiShell.Tests;

[TestClass]
public sealed class GameKeyboardTests
{
    private static uint Never(NativeInput[] _) => throw new AssertFailedException("Unintended input");
    [TestMethod]
    public void DraftCannotSubmitOrFollowFocus()
    {
        foreach (var value in new[] { "", "\r", "\n", "hello\t", "a\0b", "a\u2028", "\ud801", "\udc00", new string('x',257) })
            Assert.AreEqual(GameInputResult.Unsupported, TypeGame(new(KeyboardEditKind.Insert, value),
                false, () => true, _ => false, Never, () => 0));
        foreach (var edit in new KeyboardEdit[] { new(KeyboardEditKind.Key, Key:"Enter", KeyCode:13, Modifiers:1),
            new(KeyboardEditKind.Clear), new(KeyboardEditKind.Key, Key:"Backspace", KeyCode:13), new(KeyboardEditKind.Read) })
            Assert.AreEqual(GameInputResult.Unsupported, TypeGame(edit,false,()=>true,_=>false,Never,()=>0));
        var input = new KeyboardEdit(KeyboardEditKind.Insert, "ok");
        int probes = 0;
        Assert.AreEqual(GameInputResult.WrongWindow, TypeGame(input,false,()=> ++probes==1,_=>false,Never,()=>0));
        Assert.AreEqual(GameInputResult.KeyboardBusy, TypeGame(input,false,()=>true,k=>k==0x11,Never,()=>0));
        Assert.AreEqual(GameInputResult.Unsupported, TypeGame(input,true,()=>true,_=>false,Never,()=>0));
    }

    [TestMethod]
    public void UnicodePairsAndPartialDelivery()
    {
        const string sample = "a💡é";
        for (uint i = 0; i <= sample.Length * 2; ++i)
        {
            var calls = new List<NativeInput[]>();
            var result = TypeGame(new(KeyboardEditKind.Insert,sample),false,()=>true,_=>false,
                batch=>{calls.Add(batch);return i;},()=>0);
            Assert.AreEqual(i==0 ? GameInputResult.Rejected : i==sample.Length*2 ? GameInputResult.Delivered :
                GameInputResult.Partial,result);
            Assert.AreEqual(1+(int)(i%2),calls.Count);
            Assert.AreEqual(sample,new string(calls[0].Where(x=>x.Data.Keyboard.Flags==4)
                .Select(x=>(char)x.Data.Keyboard.Scan).ToArray()));
            if(i%2==1)
            {
                Assert.HasCount(1,calls[1]);
                Assert.AreEqual(6u,calls[1][0].Data.Keyboard.Flags);
                Assert.AreEqual(calls[0][i-1].Data.Keyboard.Scan,calls[1][0].Data.Keyboard.Scan);
            }
        }
    }
    [TestMethod]
    public void EditingKeysRequireExactMatch()
    {
        foreach(var (key,vk) in new[]{ ("Enter",13),("Backspace",8),("ArrowLeft",37),("ArrowRight",39)})
        foreach(var scan in new[]{false,true})
        {
            var edit = new KeyboardEdit(KeyboardEditKind.Key,Key:key, KeyCode:vk);
            Assert.AreEqual(GameInputResult.KeyboardBusy,TypeGame(edit,scan,()=>true,k=>k==vk,Never,()=>0));
            Assert.AreEqual(GameInputResult.Delivered,TypeGame(edit,scan,()=>true,_=>false,batch=>
            {
                Assert.HasCount(2,batch);
                Assert.AreEqual(scan ? 0 : vk,(int)batch[0].Data.Keyboard.VirtualKey);
                Assert.AreEqual(batch[0].Data.Keyboard.Flags | 2u,batch[1].Data.Keyboard.Flags);
                return 2;
            },()=>0));
        }
    }
}
