using System.Collections.Generic;
using UnityEngine;

namespace FlightSim.Platform.Presentation
{
    /// <summary>Rows follow screen geometry; left/right form a complete traversal of all candidates.</summary>
    public static class FocusNavigation
    {
        private sealed class Row { public readonly List<int> Indices = new List<int>(); public float Y, Height; }
        public static int Next(IList<Rect> bounds, int current, Vector2 direction)
        {
            if (bounds.Count == 0) return -1;
            var indices = new List<int>();
            for (int i = 0; i < bounds.Count; i++) indices.Add(i);
            indices.Sort((a,b) => { int y=bounds[b].center.y.CompareTo(bounds[a].center.y); return y!=0?y:a.CompareTo(b); });
            var rows = new List<Row>();
            foreach (int index in indices)
            {
                Rect rect = bounds[index]; Row row=rows.Count>0?rows[rows.Count-1]:null;
                float tolerance=row==null?0:Mathf.Clamp(Mathf.Min(row.Height,rect.height)*.35f,4,18);
                if(row==null||Mathf.Abs(row.Y-rect.center.y)>tolerance)
                { row=new Row { Y=rect.center.y,Height=rect.height }; rows.Add(row); }
                row.Indices.Add(index);
            }
            var ordered = new List<int>(); int selectedRow=-1;
            for(int r=0;r<rows.Count;r++)
            {
                rows[r].Indices.Sort((a,b)=>{int x=bounds[a].center.x.CompareTo(bounds[b].center.x);return x!=0?x:a.CompareTo(b);});
                ordered.AddRange(rows[r].Indices);
                if(rows[r].Indices.Contains(current))selectedRow=r;
            }
            if(selectedRow<0)return ordered[0];
            if(direction==Vector2.zero)return current;
            if(Mathf.Abs(direction.x)>=Mathf.Abs(direction.y))
            {
                int index=ordered.IndexOf(current)+(direction.x>0?1:-1);
                return ordered[(index+ordered.Count)%ordered.Count];
            }
            int targetRow=(selectedRow+(direction.y>0?-1:1)+rows.Count)%rows.Count;
            int best=rows[targetRow].Indices[0];float distance=float.MaxValue;
            foreach(int candidate in rows[targetRow].Indices)
            {
                float dx=Mathf.Abs(bounds[candidate].center.x-bounds[current].center.x);
                if(dx<distance){distance=dx;best=candidate;}
            }
            return best;
        }
    }
}
