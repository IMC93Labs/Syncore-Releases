using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SynCore.App.Services;

namespace SynCore.App;

public sealed class MiniArcadeSurface : FrameworkElement
{
    private static readonly Dictionary<string,Brush> BrushesByColor=[];
    internal MiniArcadeEngine? Engine { get; set; }
    internal bool Paused { get; set; }
    private static readonly Brush Green=Ink("#B2FF2F"),Cyan=Ink("#37DDEB"),White=Ink("#E6F4F4"),Muted=Ink("#70949F"),Dark=Ink("#08121D");
    private static readonly Pen GridPen=Stroke("#142837",.6),FloorPen=Stroke("#285363",1);
    private static readonly DrawingGroup GridDrawing=CreateGrid();
    private static DrawingGroup CreateGrid()
    {
        var drawing=new DrawingGroup();using(var dc=drawing.Open())
        {
            for(var x=0;x<720;x+=24)dc.DrawLine(GridPen,new(x,0),new(x,360));
            for(var y=0;y<360;y+=24)dc.DrawLine(GridPen,new(0,y),new(720,y));
        }
        drawing.Freeze();return drawing;
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);if(ActualWidth<=0||ActualHeight<=0)return;
        dc.PushTransform(new ScaleTransform(ActualWidth/720,ActualHeight/360));
        dc.DrawRoundedRectangle(Ink("#4808121D"),null,new(0,0,720,360),10,10);
        var game=Engine;if(game is null){dc.Pop();return;}
        dc.PushClip(new RectangleGeometry(new(0,0,720,360),10,10));
        dc.DrawDrawing(GridDrawing);
        for(var i=0;i<26;i++){var x=(i*137+720-game.Elapsed*8)%720;var y=(i*79)%280;dc.DrawEllipse(i%3==0?Muted:Ink("#355261"),null,new(x,y),i%3==0?1.6:1,i%3==0?1.6:1);}
        switch(game.Game)
        {
            case MiniArcadeGame.Snake: Snake(dc,game);break;
            case MiniArcadeGame.DinoRun: Dino(dc,game);break;
            case MiniArcadeGame.Flappy: Flappy(dc,game);break;
            case MiniArcadeGame.Breakout: Breakout(dc,game);break;
        }
        if(!game.Started||game.IsOver||Paused)
        {
            dc.DrawRoundedRectangle(Ink("#D009131E"),Stroke("#355B61",1),new(142,132,436,98),13,13);
            Text(dc,Paused?"EN PAUSA":game.IsOver?"¡OTRA PARTIDA!":"¿UNA PARTIDA MIENTRAS CARGA?",new(360,155),19,White,true);
            Text(dc,Paused?"Continúa al volver a SYNCORE":game.IsOver?"A / ✕ / Espacio para reiniciar":"A / ✕ / Espacio para empezar",new(360,188),14,Muted,true);
        }
        dc.Pop();dc.Pop();
    }
    private static void Snake(DrawingContext dc,MiniArcadeEngine game)
    {
        var food=new Point(game.Food.X*22+19,game.Food.Y*21+12);var pulse=1+Math.Sin(game.Elapsed*6)*.2;
        dc.DrawEllipse(Ink("#2CB2FF2F"),null,food,15*pulse,15*pulse);dc.DrawEllipse(Cyan,null,food,6,6);
        for(var i=game.Snake.Count-1;i>=0;i--)
        {
            var current=game.Snake[i];var previous=game.PreviousSnake[Math.Min(i,game.PreviousSnake.Count-1)];var tween=game.SnakeTween;
            var p=new ArcadePoint(previous.X+(current.X-previous.X)*tween,previous.Y+(current.Y-previous.Y)*tween);var rect=new Rect(p.X*22+9,p.Y*21+3,20,19);
            dc.DrawRoundedRectangle(i==0?Green:Ink(i%2==0?"#74CF25":"#4B9C32"),null,rect,6,6);
            if(i==0){dc.DrawEllipse(Dark,null,new(rect.X+14,rect.Y+5),2,2);dc.DrawEllipse(Dark,null,new(rect.X+14,rect.Y+13),2,2);}
        }
    }
    private static void Dino(DrawingContext dc,MiniArcadeEngine game)
    {
        // Vector silhouette, skyline and scrolling terrain are generated locally.
        for(var i=0;i<9;i++){var x=(i*109-game.Elapsed*17+1440)%900-90;dc.DrawRoundedRectangle(Ink("#152D3A"),null,new(x,245-i%3*24,48,57+i%3*24),4,4);}
        dc.DrawLine(FloorPen,new(0,303),new(720,303));
        for(var i=0;i<26;i++){var x=(i*37-game.Elapsed*180+10000)%760;dc.DrawLine(FloorPen,new(x,322+i%3*9),new(x+12,322+i%3*9));}
        foreach(var o in game.Obstacles)
        {
            dc.DrawRoundedRectangle(Cyan,null,new(o.X,o.Y,o.Width,302-o.Y),4,4);
            dc.DrawRoundedRectangle(Cyan,null,new(o.X-9,o.Y+12,10,8),3,3);
            dc.DrawRoundedRectangle(Cyan,null,new(o.X+o.Width-1,o.Y+21,11,8),3,3);
        }
        var y=game.PlayerY;dc.DrawRoundedRectangle(Green,null,new(96,y+13,32,25),5,5);dc.DrawRoundedRectangle(Green,null,new(114,y,29,22),5,5);
        dc.DrawRectangle(Dark,null,new(135,y+5,4,4));dc.DrawRectangle(Green,null,new(84,y+15,14,9));
        var stride=Math.Sin(game.Elapsed*22)*4;dc.DrawRectangle(Green,null,new(101,y+34,7,10+stride));dc.DrawRectangle(Green,null,new(120,y+34,7,10-stride));
    }
    private static void Flappy(DrawingContext dc,MiniArcadeEngine game)
    {
        foreach(var o in game.Obstacles)
        {
            dc.DrawRoundedRectangle(Ink("#214D48"),Stroke("#85D82D",1.5),new(o.X,-8,o.Width,o.Y+8),5,5);
            dc.DrawRoundedRectangle(Ink("#214D48"),Stroke("#85D82D",1.5),new(o.X,o.Y+o.Height,o.Width,370-o.Y-o.Height),5,5);
            dc.DrawRoundedRectangle(Green,null,new(o.X-5,o.Y-13,o.Width+10,13),3,3);
            dc.DrawRoundedRectangle(Green,null,new(o.X-5,o.Y+o.Height,o.Width+10,13),3,3);
        }
        var y=game.PlayerY;dc.DrawEllipse(Ink("#2537DDEB"),null,new(150,y),23,23);dc.DrawEllipse(Cyan,null,new(150,y),15,12);
        dc.DrawEllipse(White,null,new(156,y-4),5,5);dc.DrawEllipse(Dark,null,new(158,y-4),2,2);
        dc.DrawRoundedRectangle(Green,null,new(136,y+Math.Sin(game.Elapsed*16)*3,16,7),4,4);dc.DrawRectangle(Green,null,new(162,y-1,9,4));
    }
    private static void Breakout(DrawingContext dc,MiniArcadeEngine game)
    {
        foreach(var b in game.Bricks)
        {
            var brush=b.Y<70?Green:b.Y<105?Cyan:Ink("#7297FF");dc.DrawRoundedRectangle(brush,null,new(b.X,b.Y,b.Width,b.Height),4,4);
            dc.DrawRoundedRectangle(Ink("#35FFFFFF"),null,new(b.X+2,b.Y+2,b.Width-4,3),1,1);
        }
        dc.DrawRoundedRectangle(Ink("#35B2FF2F"),null,new(game.Paddle-57,320,114,17),8,8);
        dc.DrawRoundedRectangle(Green,null,new(game.Paddle-51,322,102,10),5,5);
        dc.DrawEllipse(Ink("#3237DDEB"),null,new(game.Ball.X,game.Ball.Y),14,14);dc.DrawEllipse(White,null,new(game.Ball.X,game.Ball.Y),6,6);
    }
    private void Text(DrawingContext dc,string text,Point point,double size,Brush ink,bool centered=false)
    {
        var formatted=new FormattedText(text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,new Typeface("Segoe UI Semibold"),size,ink,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(formatted,new(centered?point.X-formatted.Width/2:point.X,point.Y));
    }
    private static Brush Ink(string color)
    {
        if(BrushesByColor.TryGetValue(color,out var existing))return existing;
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));brush.Freeze();BrushesByColor[color]=brush;return brush;
    }
    private static Pen Stroke(string color,double width){var pen=new Pen(Ink(color),width);pen.Freeze();return pen;}
}
