using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace OpenDispatcher
{
    /// <summary>Runs work on the game's main thread, watches for movement and shows who is waiting.</summary>
    public class Updater : MonoBehaviour
    {
        private static GameObject? rootObject;
        private static volatile bool running;
        private static readonly ConcurrentQueue<(Action run, Action cancel)> taskQueue = new ConcurrentQueue<(Action, Action)>();
        private string waitingText = "";
        private GUIStyle? noticeStyle;

        public static void Create()
        {
            if (rootObject != null) return;
            running = true;
            rootObject = new GameObject("OpenDispatcher");
            DontDestroyOnLoad(rootObject);
            rootObject.AddComponent<Updater>();
        }

        public static void Destroy()
        {
            running = false;
            // Nobody will run these anymore, so don't leave web requests waiting for them.
            while (taskQueue.TryDequeue(out var task)) task.cancel();
            if (rootObject == null) return;
            GameObject.Destroy(rootObject);
            rootObject = null;
        }

        public void Start()
        {
            StartCoroutine(CheckPlayerTransformCoro());
            StartCoroutine(CheckTrainsetsCoro());
            StartCoroutine(DeferredEventsCoro());
        }

        // Not in OnGUI: the mod list must not change while Unity is drawing it.
        public void Update() => Main.UpdateWebIcon();

        public void OnApplicationQuit()
        {
            Main.StopServer();
        }

        public void OnGUI()
        {
            if (Event.current.type == EventType.Layout)
            {
                var names = Lobby.Waiting().Select(m => m.Name).ToList();
                waitingText = names.Count == 0 ? ""
                    : $"{string.Join(", ", names)} {(names.Count == 1 ? "wants" : "want")} to join your map.\nAnswer in the mod menu (Ctrl+F10) or on the map page.";
            }
            if (waitingText.Length == 0) return;
            noticeStyle ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, wordWrap = true, richText = false };
            noticeStyle.fontSize = Mathf.Max(14, Screen.height / 55);
            noticeStyle.normal.textColor = Color.white;
            float width = Mathf.Min(Screen.width * 0.5f, noticeStyle.fontSize * 34);
            float height = noticeStyle.CalcHeight(new GUIContent(waitingText), width) + noticeStyle.fontSize;
            GUI.Box(new Rect((Screen.width - width) / 2, noticeStyle.fontSize, width, height), waitingText, noticeStyle);
        }

        private IEnumerator CheckPlayerTransformCoro()
        {
            while (true)
            {
                yield return WaitFor.Seconds(0.1f);
                PlayerData.CheckTransform();
            }
        }

        private IEnumerator CheckTrainsetsCoro()
        {
            while (true)
            {
                foreach (var trainset in Trainset.allSets)
                {
                    if (!trainset.firstCar.isStationary)
                        CarUpdater.MarkTrainsetAsDirty(trainset);
                }
                yield return null;
            }
        }

        private IEnumerator DeferredEventsCoro()
        {
            while (true)
            {
                while (taskQueue.TryDequeue(out var task)) task.run();
                yield return null;
            }
        }

        public static Task<T> RunOnMainThread<T>(Func<T> func)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!running)
            {
                tcs.SetCanceled();
                return tcs.Task;
            }
            taskQueue.Enqueue((() =>
            {
                try { tcs.TrySetResult(func()); }
                catch (Exception e) { tcs.TrySetException(e); }
            }, () => tcs.TrySetCanceled()));
            return tcs.Task;
        }
    }
}
