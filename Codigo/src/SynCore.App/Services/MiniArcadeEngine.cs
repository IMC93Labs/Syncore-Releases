namespace SynCore.App.Services;

internal readonly record struct ArcadePoint(double X,double Y);
internal readonly record struct ArcadeObstacle(double X,double Y,double Width,double Height);

// Bounded, fixed-cost simulation. No threads, sleep, I/O, controller ownership or game-process calls.
internal sealed class MiniArcadeEngine
{
    internal const double Width=720,Height=360,Ground=302;
    private readonly Random random;
    private readonly List<ArcadePoint> snake=[];
    private readonly List<ArcadePoint> previousSnake=[];
    private readonly List<ArcadeObstacle> obstacles=[];
    private readonly List<ArcadeObstacle> bricks=[];
    private int dx=1,dy,nextDx=1,nextDy;
    private double accumulator,spawn,velocity,ballVx,ballVy,paddleTarget,runElapsed;
    private bool turnQueued;
    internal MiniArcadeEngine(int? seed=null){random=seed.HasValue?new(seed.Value):new();Reset(MiniArcadeGame.Snake);}
    internal MiniArcadeGame Game { get; private set; }
    internal bool IsOver { get; private set; }
    internal bool Started { get; private set; }
    internal int Score { get; private set; }
    internal double Elapsed { get; private set; }
    internal double PlayerY { get; private set; }
    internal double Paddle { get; private set; }
    internal ArcadePoint Ball { get; private set; }
    internal ArcadePoint Food { get; private set; }
    internal IReadOnlyList<ArcadePoint> Snake=>snake;
    internal IReadOnlyList<ArcadePoint> PreviousSnake=>previousSnake;
    internal double SnakeTween=>Started&&!IsOver?Math.Clamp(accumulator/Math.Max(.075,.14-Score*.0003),0,1):1;
    internal IReadOnlyList<ArcadeObstacle> Obstacles=>obstacles;
    internal IReadOnlyList<ArcadeObstacle> Bricks=>bricks;
    internal int Cue { get; private set; }
    internal void Reset(MiniArcadeGame game)
    {
        Game=game;IsOver=Started=false;Score=0;Elapsed=accumulator=spawn=velocity=runElapsed=0;Cue=0;
        dx=nextDx=1;dy=nextDy=0;turnQueued=false;
        snake.Clear();snake.AddRange([new(7,9),new(6,9),new(5,9),new(4,9)]);
        previousSnake.Clear();previousSnake.AddRange(snake);
        Food=new(19,9);obstacles.Clear();bricks.Clear();
        PlayerY=game==MiniArcadeGame.Flappy?Height/2:Ground-43;
        Paddle=paddleTarget=Width/2;Ball=new(Paddle,Height-57);ballVx=190;ballVy=-240;
        for(var row=0;row<4;row++)for(var column=0;column<10;column++)bricks.Add(new(29+column*67,39+row*25,59,17));
    }
    internal void Act(ConsoleAction action)
    {
        if(action==ConsoleAction.Accept)
        {
            if(IsOver){Reset(Game);return;}
            Started=true;
            if(Game==MiniArcadeGame.DinoRun&&PlayerY>=Ground-43-.5){velocity=-550;Cue++;}
            if(Game==MiniArcadeGame.Flappy){velocity=-245;Cue++;}
            return;
        }
        if(action==ConsoleAction.Up&&Game is MiniArcadeGame.DinoRun or MiniArcadeGame.Flappy){Act(ConsoleAction.Accept);return;}
        if(Game==MiniArcadeGame.Snake&&!IsOver)
        {
            var direction=action switch{ConsoleAction.Left=>(-1,0),ConsoleAction.Right=>(1,0),ConsoleAction.Up=>(0,-1),ConsoleAction.Down=>(0,1),_=>(0,0)};
            if(!turnQueued&&direction!=(0,0)&&direction!=(-dx,-dy)){nextDx=direction.Item1;nextDy=direction.Item2;turnQueued=true;Started=true;}
        }
        if(Game==MiniArcadeGame.Breakout&&action is ConsoleAction.Left or ConsoleAction.Right)
            paddleTarget=Math.Clamp(paddleTarget+(action==ConsoleAction.Left?-65:65),51,Width-51);
    }
    internal void Step(double seconds,double horizontal=0)
    {
        if(IsOver)return;
        var dt=Math.Clamp(seconds,0,.05); // a busy dispatcher never triggers catch-up work
        Elapsed+=dt;
        if(Game==MiniArcadeGame.Breakout)
        {
            if(horizontal!=0)paddleTarget=Math.Clamp(Paddle+horizontal*430*dt,51,Width-51);
            Paddle+=Math.Clamp(paddleTarget-Paddle,-550*dt,550*dt);
            if(!Started)Ball=new(Paddle,Height-57);
        }
        if(!Started)return;
        runElapsed+=dt;
        switch(Game)
        {
            case MiniArcadeGame.Snake: StepSnake(dt);break;
            case MiniArcadeGame.DinoRun: StepDino(dt);break;
            case MiniArcadeGame.Flappy: StepFlappy(dt);break;
            case MiniArcadeGame.Breakout: StepBreakout(dt);break;
        }
    }
    private void StepSnake(double dt)
    {
        accumulator+=dt;if(accumulator<Math.Max(.075,.14-Score*.0003))return;accumulator=0;
        dx=nextDx;dy=nextDy;turnQueued=false;var head=new ArcadePoint(snake[0].X+dx,snake[0].Y+dy);var eats=head==Food;
        if(head.X<0||head.X>=32||head.Y<0||head.Y>=16||snake.Take(snake.Count-(eats?0:1)).Contains(head)){End();return;}
        previousSnake.Clear();previousSnake.AddRange(snake);snake.Insert(0,head);
        if(!eats){snake.RemoveAt(snake.Count-1);return;}
        Score+=10;Cue++;
        var free=Enumerable.Range(0,512).Select(i=>new ArcadePoint(i%32,i/32)).Where(p=>!snake.Contains(p)).ToArray();
        if(free.Length==0){End();return;}Food=free[random.Next(free.Length)];
    }
    private void StepDino(double dt)
    {
        velocity+=1450*dt;PlayerY=Math.Min(Ground-43,PlayerY+velocity*dt);if(PlayerY>=Ground-43)velocity=0;
        spawn-=dt;var speed=245+Math.Min(130,runElapsed*2.6);
        if(spawn<=0){obstacles.Add(new(Width+20,Ground-30-random.Next(20),22+random.Next(18),52));spawn=1.3+random.NextDouble()*.65;}
        for(var i=obstacles.Count-1;i>=0;i--)
        {
            var o=obstacles[i] with{X=obstacles[i].X-speed*dt};obstacles[i]=o;
            if(o.X+o.Width<0){obstacles.RemoveAt(i);continue;}
            if(Overlaps(98,PlayerY+5,30,35,o.X,o.Y,o.Width,Ground-o.Y)){End();return;}
        }
        Score=(int)(runElapsed*10);
    }
    private void StepFlappy(double dt)
    {
        velocity=Math.Min(420,velocity+690*dt);PlayerY+=velocity*dt;spawn-=dt;
        if(PlayerY<12||PlayerY>Height-24){End();return;}
        if(spawn<=0){obstacles.Add(new(Width+30,70+random.Next(110),64,126));spawn=1.75;}
        for(var i=obstacles.Count-1;i>=0;i--)
        {
            var before=obstacles[i];var o=before with{X=before.X-182*dt};obstacles[i]=o;
            if(before.X+o.Width>=149&&o.X+o.Width<149){Score++;Cue++;}
            if(o.X+o.Width<0){obstacles.RemoveAt(i);continue;}
            if(o.X<164&&o.X+o.Width>136&&(PlayerY-11<o.Y||PlayerY+11>o.Y+o.Height)){End();return;}
        }
    }
    private void StepBreakout(double dt)
    {
        var previous=Ball;Ball=new(Ball.X+ballVx*dt,Ball.Y+ballVy*dt);
        if(Ball.X<8){Ball=Ball with{X=8};ballVx=Math.Abs(ballVx);}if(Ball.X>Width-8){Ball=Ball with{X=Width-8};ballVx=-Math.Abs(ballVx);}
        if(Ball.Y<8){Ball=Ball with{Y=8};ballVy=Math.Abs(ballVy);}
        if(Ball.Y>Height+9){End();return;}
        if(ballVy>0&&previous.Y<=Height-44&&Ball.Y>=Height-44&&Math.Abs(Ball.X-Paddle)<=59)
        {
            var offset=Math.Clamp((Ball.X-Paddle)/51,-1,1);ballVx=offset*285;ballVy=-Math.Sqrt(330*330-ballVx*ballVx);Ball=Ball with{Y=Height-44};Cue++;
        }
        for(var i=bricks.Count-1;i>=0;i--)
        {
            var b=bricks[i];if(!Overlaps(Ball.X-6,Ball.Y-6,12,12,b.X,b.Y,b.Width,b.Height))continue;
            bricks.RemoveAt(i);Score+=10;Cue++;
            if(previous.X+6<=b.X||previous.X-6>=b.X+b.Width)ballVx=-ballVx;else ballVy=-ballVy;
            Ball=previous;break;
        }
        if(bricks.Count==0){IsOver=true;Cue++;}
    }
    private void End(){IsOver=true;Cue++;}
    private static bool Overlaps(double x,double y,double w,double h,double bx,double by,double bw,double bh)=>x<bx+bw&&x+w>bx&&y<by+bh&&y+h>by;
}
