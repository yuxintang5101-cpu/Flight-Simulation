using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace FlightSim.Platform.Unity.Controls
{
    /// <summary>Pointing data, independent of the flight recorder and simulation pause.</summary>
    public sealed class HatInteractionLog : IDisposable
    {
        public string DirectoryPath { get; }
        public int Confirmations { get; private set; }
        public int Misses { get; private set; }
        private StreamWriter writer;
        private readonly double start;
        private readonly Func<double> clock;
        private double nextFlush;
        public HatInteractionLog(string directory, string metadataJson, Func<double> monotonicClock)
        {
            DirectoryPath = directory; clock = monotonicClock; start = clock();
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "devices-and-mapping.json"), metadataJson, new UTF8Encoding(false));
            writer = new StreamWriter(Path.Combine(directory, "interactions.csv"), false, new UTF8Encoding(false));
            writer.WriteLine("utc_time,elapsed_s,frame,event,mode,screen,display_index,coordinate_space,raw_x,raw_y,up,down,left,right,confirm_held,back_held,cursor_x_px,cursor_y_px,delta_px,path_distance_px,direction_corrections,target_id,target_x_px,target_y_px,target_width_px,target_height_px,handled,focus_step_count");
        }
        public void Record(string kind, string mode, string screen, int display, string space,
            Vector2 raw, bool confirm, bool back, Vector2 position, float delta, float distance,
            int corrections, string target = "", Rect bounds = default, bool handled = false, int focusSteps = 0)
        {
            if (writer == null) return;
            if (kind == "confirm") { Confirmations++; if (!handled) Misses++; }
            object[] fields = { DateTime.UtcNow.ToString("O"), clock()-start, Time.frameCount,
                kind, mode, screen, display, space, raw.x, raw.y, raw.y>0?1:0, raw.y<0?1:0,
                raw.x<0?1:0, raw.x>0?1:0, confirm?1:0, back?1:0, position.x, position.y,
                delta, distance, corrections, target, bounds.x, bounds.y, bounds.width, bounds.height, handled?1:0, focusSteps };
            writer.WriteLine(string.Join(",", Array.ConvertAll(fields, Csv)));
            if (clock() >= nextFlush || kind == "confirm") { writer.Flush(); nextFlush = clock()+1; }
        }
        private static string Csv(object value)
        {
            string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            return text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\""+text.Replace("\"", "\"\"")+"\"" : text;
        }
        public void Dispose()
        {
            if (writer == null) return;
            writer.Dispose(); writer = null;
            File.WriteAllText(Path.Combine(DirectoryPath, "summary.json"),
                "{\"confirmations\":"+Confirmations+",\"unhandled_confirmations\":"+Misses+"}");
        }
    }
}
