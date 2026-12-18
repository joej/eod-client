// SPDX-License-Identifier: GPL-3.0-or-later

using DaocAssets.Ui;

namespace DaocAssets.Tests;

public class UiXmlTests
{
    // The layout of the install's interface files, with our own names and values.
    private const string Window = """
        <?xml version="1.0" encoding="ISO-8859-1"?>
        <Root_Element ID="DAOCUi">
          <WindowTemplate>
            <Name>test_window</Name>
            <Width>1024</Width>
            <Height>768</Height>
            <StaticFileImageDef><ControlId>1</ControlId><Canvasname>bg_canvas</Canvasname>
              <Position><X>-1</X><Y>0</Y></Position></StaticFileImageDef>
            <ButtonDef><TemplateName>wide</TemplateName><ControlId>7</ControlId><Label>Go</Label>
              <Adapter>go_text</Adapter><Position><X>10</X><Y>20</Y></Position></ButtonDef>
            <LabelDef><ControlId>7</ControlId><Position><X>30</X><Y>40</Y></Position><Size><X>100</X><Y>12</Y></Size></LabelDef>
            <LabelDef><Position><X>5</X><Y>6</Y></Position><Width>60</Width><Height>16</Height><Data>Face</Data>
              <Color><R>206</R><G>169</G><B>90</B></Color><Alignment><CenterHorizontally>true</CenterHorizontally></Alignment></LabelDef>
            <CloseButton>false</CloseButton>
          </WindowTemplate>
        </Root_Element>
        """;

    private const string Styles = """
        <?xml version="1.0" encoding="ISO-8859-1"?>
        <XML ID="DAOCUi">
          <ButtonTemplate>
            <Name>wide</Name>
            <Size><X>102</X><Y>21</Y></Size>
            <Font><Name>medium</Name><ColorNormal><R>192</R><G>191</G><B>190</B><A>255</A></ColorNormal></Font>
            <Texture><TextureName>sheet</TextureName><Normal><X>0</X><Y>106</Y></Normal></Texture>
          </ButtonTemplate>
          <ButtonTemplate>
            <Name>bare</Name>
            <Texture><TextureName>none</TextureName></Texture>
          </ButtonTemplate>
          <ImageAreaTemplate><Name>marker</Name><TextureName>dots</TextureName></ImageAreaTemplate>
        </XML>
        """;

    [Fact]
    public void AWindowKeepsItsControlsInOrder()
    {
        UiWindow w = Assert.Single(UiWindow.Parse(Window));
        Assert.Equal("test_window", w.Name);
        Assert.Equal((1024, 768), (w.Width, w.Height));
        Assert.Equal(4, w.Controls.Count);
        Assert.Equal(new UiControl("StaticFileImageDef", "1", null, "bg_canvas", null, null, -1, 0, null, null), w.Controls[0]);
        Assert.Equal(new UiControl("ButtonDef", "7", "wide", null, "Go", "go_text", 10, 20, null, null), w.ById("7"));
        Assert.Equal(100, w.Controls[2].Width);
        UiControl face = w.Controls[3];
        Assert.Null(face.Id);
        Assert.Equal((60, 16), (face.Width, face.Height));
        Assert.Equal("Face", face.Text("Data"));
        Assert.Equal((206, 169, 90, 255), face.Colour("Color"));
        Assert.True(face.Flag("Alignment.CenterHorizontally"));
        Assert.False(face.Flag("Alignment.CenterVertically"));
        Assert.Same(w.ById("7"), w.ByAdapter("go_text"));
    }

    [Fact]
    public void TemplatesReadByDottedPath()
    {
        UiStyles styles = UiStyles.Parse(Styles);
        Assert.Equal(3, styles.Count);
        UiTemplate wide = styles["WIDE"]!;
        Assert.Equal("ButtonTemplate", wide.Kind);
        Assert.Equal((102, 21), wide.Point("Size"));
        Assert.Equal((192, 191, 190, 255), wide.Colour("Font.ColorNormal"));
        Assert.Equal((0, 106), wide.Point("Texture.Normal"));
        Assert.Null(wide.Point("Texture.Pressed"));
        Assert.Equal("sheet", wide.TextureName);
        Assert.Null(styles["bare"]!.TextureName);
        Assert.Equal("dots", styles["marker"]!.TextureName);
        Assert.Null(styles["missing"]);
        Assert.Null(styles[null]);
    }

    [Fact]
    public void AssetsMapNamesToFiles()
    {
        UiAssets assets = UiAssets.Parse("""
            <Root ID="DAOCUi">
              <Font><Name>medium</Name><File>ui/fonts/text_10_px.tga</File></Font>
              <Texture><Name>sheet</Name><File>archive://pregame/pregame.mpk:misc.tga</File></Texture>
              <Canvas><Name>bg_canvas</Name><File>archive://pregame/pregame.mpk:bg.tga</File></Canvas>
            </Root>
            """);
        Assert.Equal("misc.tga", UiAssets.FileName(assets.Textures["SHEET"]));
        Assert.Equal("bg.tga", UiAssets.FileName(assets.Canvases["bg_canvas"]));
        Assert.Equal("text_10_px.tga", UiAssets.FileName(assets.Fonts["medium"]));
    }

    // The pregame dialogs: a check box's text is its Data, an AdapterName stands for Adapter ("none" = none), and the
    // invisible buttons spell their size in lower case (login.xml, realm_selection.xml).
    [Fact]
    public void ReadsCheckBoxesAdapterNamesAndLowerCaseSizes()
    {
        UiWindow w = UiWindow.Parse("""
            <Root_Element ID="DAOCUi"><WindowTemplate><Name>login</Name><Width>320</Width><Height>146</Height>
              <CheckBoxDef><ControlId>1005</ControlId><Position><X>270</X><Y>85</Y></Position>
                <TemplateName>generic_check</TemplateName><AdapterName>none</AdapterName><Data>Save</Data></CheckBoxDef>
              <EditBoxDef><TemplateName>generic_editbox</TemplateName><ControlId>1003</ControlId>
                <Position><X>125</X><Y>10</Y></Position><Width>256</Width><Height>32</Height>
                <AdapterName>username_text</AdapterName></EditBoxDef>
              <InvisibleButtonDef><ControlId>1014</ControlId><Position><X>0</X><Y>0</Y></Position>
                <width>341</width><height>640</height></InvisibleButtonDef>
            </WindowTemplate></Root_Element>
            """)[0];
        UiControl check = w.ById("1005")!;
        Assert.Equal("Save", check.Label);
        Assert.Null(check.Adapter);
        Assert.Equal("username_text", w.ById("1003")!.Adapter);
        Assert.Same(w.ById("1003"), w.ByAdapter("username_text"));
        UiControl column = w.ById("1014")!;
        Assert.Equal((341, 640), (column.Width, column.Height));
    }
}
