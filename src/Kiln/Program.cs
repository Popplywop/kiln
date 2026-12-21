using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

await App.Run(new KilnModel(), theme: Theme.Dark);

sealed record KilnModel : Model
{
    public override Step Update(IMsg msg) => msg switch
    {
        KeyMsg { Key: ConsoleKey.Q } => (this, Cmd.Quit()),
        _ => this,
    };

    public override IWidget View() =>
        new BorderBox("Kiln", body: new TextBlock("A terminal IDE for SQL Server. q quits."));
}
