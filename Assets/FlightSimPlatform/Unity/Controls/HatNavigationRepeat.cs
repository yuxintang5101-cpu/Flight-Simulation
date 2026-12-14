using UnityEngine;

namespace FlightSim.Platform.Unity.Controls
{
    public sealed class HatNavigationRepeat
    {
        public const float InitialDelaySeconds=.4f;
        public const float RepeatIntervalSeconds=.16f;
        public int Corrections { get; private set; }
        private Vector2 held, lastNonzero;
        private double next;
        public void Reset(){held=lastNonzero=Vector2.zero;next=0;Corrections=0;}
        public bool Tick(Vector2 raw,double now,out Vector2 direction)
        {
            direction=raw==Vector2.zero?Vector2.zero:
                Mathf.Abs(raw.x)>=Mathf.Abs(raw.y)?new Vector2(Mathf.Sign(raw.x),0):new Vector2(0,Mathf.Sign(raw.y));
            if(direction==Vector2.zero){held=Vector2.zero;return false;}
            if(direction!=held)
            {
                if(lastNonzero!=Vector2.zero&&direction!=lastNonzero)Corrections++;
                held=lastNonzero=direction;next=now+InitialDelaySeconds;return true;
            }
            if(now+1e-7<next)return false;
            next=now+RepeatIntervalSeconds;return true;
        }
    }
}
