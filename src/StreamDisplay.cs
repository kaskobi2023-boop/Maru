using System;
using System.Collections.Generic;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // Display only user-facing text and published summaries. Tool arguments are counted, never
    // executed here. The agent waits for response.completed before handling any tool call.
    internal sealed class StreamDisplay
    {
        private readonly Action<string, string> log;
        private readonly Action<string, long, bool> progress;
        private readonly Dictionary<long, string> tools = new Dictionary<long, string>();
        private readonly Dictionary<string, int> displayed = new Dictionary<string, int>();
        private readonly Dictionary<long, long> sizes = new Dictionary<long, long>();
        private string last;

        internal StreamDisplay(Action<string, string> log, Action<string, long, bool> progress)
        {
            this.log = log;
            this.progress = progress;
        }

        // The same part can arrive as deltas, a complete part, a complete item and final output.
        private void Text(long index, long part, bool summary, string value, bool complete)
        {
            if (String.IsNullOrEmpty(value)) return;
            string key = (summary ? "s" : "m") + index + "/" + part;
            int length;
            displayed.TryGetValue(key, out length);
            if (complete) {
                if (value.Length <= length) return;
                value = value.Substring(length);
            }
            if (last != key) log(summary ? "summary" : "assistant", "");
            last = key;
            log(summary ? "summary_delta" : "delta", value);
            displayed[key] = length + value.Length;
            progress(summary ? "추론 요약 받는 중" : "답변 받는 중", displayed[key], true);
        }

        private void Item(long index, Obj item)
        {
            int n = 0;
            if (item.Text("type") == "reasoning") {
                foreach (var part in item.Items("summary")) {
                    if (part.Text("type") == "summary_text") Text(index, n, true, part.Text("text"), true);
                    n++;
                }
            } else if (item.Text("type") == "message") {
                foreach (var part in item.Items("content")) {
                    if (part.Text("type") == "output_text" || part.Text("type") == "refusal" || part.Text("type") == "")
                        Text(index, n, false, part.Text("text") + part.Text("refusal"), true);
                    n++;
                }
            }
        }

        internal void Finish(List<Obj> items)
        {
            for (int i = 0; i < items.Count; i++) Item(i, items[i]);
        }

        internal void Event(Obj ev)
        {
            long index = ev.Number("output_index");
            Obj item = ev.Value("item") as Obj;
            switch (ev.Text("type")) {
                case "response.created":
                case "response.in_progress":
                    progress("모델이 응답을 준비하는 중", 0, true);
                    break;
                case "response.output_item.added":
                    if (item.Text("type") == "reasoning") progress("모델이 추론하는 중", 0, true);
                    if (item.Text("type") == "function_call") {
                        tools[index] = Agent.ToolLabel(item.Text("name")) + " 준비 중";
                        progress(tools[index], 0, true);
                    }
                    break;
                case "response.function_call_arguments.delta":
                    long size;
                    sizes.TryGetValue(index, out size);
                    sizes[index] = size + ev.Text("delta").Length;
                    string label;
                    if (!tools.TryGetValue(index, out label)) label = "도구 호출 준비 중";
                    progress(label, sizes[index], true);
                    break;
                case "response.reasoning_summary_text.delta":
                    Text(index, ev.Number("summary_index"), true, ev.Text("delta"), false);
                    break;
                case "response.reasoning_summary_text.done":
                    Text(index, ev.Number("summary_index"), true, ev.Text("text"), true);
                    break;
                case "response.reasoning_summary_part.done":
                    Obj part = ev.Value("part") as Obj;
                    if (part.Text("type") == "summary_text") Text(index, ev.Number("summary_index"), true, part.Text("text"), true);
                    break;
                case "response.output_text.delta":
                case "response.refusal.delta":
                    Text(index, ev.Number("content_index"), false, ev.Text("delta"), false);
                    break;
                case "response.output_item.done":
                    Item(index, item);
                    if (item.Text("type") == "function_call") progress(Agent.ToolLabel(item.Text("name")) + " 요청 확인 중", 0, true);
                    break;
            }
        }
    }
}
