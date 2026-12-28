// NSLT-VR: Skip IntroTimeline Helper flyby when CameraIntro is Disabled.
using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Playables;

namespace NSLTVR
{
    public static class IntroTimelineSkipper
    {

        public static void Install(Harmony harmony)
        {
            try
            {
                Type timelineHelperType = AccessTools.TypeByName("Playful.SuperLucky.Timeline.TimelineHelper");
                if (timelineHelperType == null)
                {
                    Plugin.Log.LogInfo("IntroTimelineSkipper: TimelineHelper type not found, skipping patch.");
                    return;
                }

                MethodInfo startSequenceMethod = AccessTools.Method(timelineHelperType, "StartSequence");
                if (startSequenceMethod == null)
                {
                    Plugin.Log.LogInfo("IntroTimelineSkipper: StartSequence method not found, skipping patch.");
                    return;
                }

                harmony.Patch(
                    startSequenceMethod,
                    postfix: new HarmonyMethod(typeof(IntroTimelineSkipper), "StartSequencePostfix")
                );

                Plugin.Log.LogInfo("IntroTimelineSkipper: Successfully patched TimelineHelper.StartSequence().");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("IntroTimelineSkipper: Failed to install patch: " + e);
            }
        }

        private static void StartSequencePostfix(object __instance)
        {
            try
            {
                if (Plugin.CameraIntro.Value != CameraIntroMode.Disabled)
                {
                    return;
                }

                Component component = __instance as Component;
                if (component == null || component.gameObject.name != "IntroTimeline Helper")
                {
                    return;
                }

                FieldInfo directorField = component.GetType().GetField(
                    "_playableDirector",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                );

                if (directorField == null)
                {
                    return;
                }

                PlayableDirector director = directorField.GetValue(component) as PlayableDirector;
                if (director == null || director.duration <= 0.1f)
                {
                    return;
                }

                // Inspect director.playableAsset via reflection to find earliest dialogue clip start
                double earliestDialogueStart = double.MaxValue;
                bool foundDialogueClip = false;

                try
                {
                    object playableAsset = director.playableAsset;
                    if (playableAsset != null)
                    {
                        Type timelineAssetType = playableAsset.GetType();
                        Plugin.Log.LogInfo(string.Format(
                            "IntroTimelineSkipper: playableAsset type: {0}, name: '{1}'",
                            timelineAssetType.FullName,
                            timelineAssetType.Name
                        ));

                        // Try to get output tracks via reflection
                        MethodInfo getOutputTracksMethod = timelineAssetType.GetMethod("GetOutputTracks");
                        if (getOutputTracksMethod != null)
                        {
                            object tracksObj = getOutputTracksMethod.Invoke(playableAsset, null);
                            if (tracksObj != null)
                            {
                                Type tracksType = tracksObj.GetType();
                                MethodInfo enumeratorMethod = tracksType.GetMethod("GetEnumerator");
                                if (enumeratorMethod != null)
                                {
                                    object enumerator = enumeratorMethod.Invoke(tracksObj, null);
                                    Type enumeratorType = enumerator.GetType();
                                    MethodInfo moveNextMethod = enumeratorType.GetMethod("MoveNext");
                                    PropertyInfo currentProp = enumeratorType.GetProperty("Current");

                                    while ((bool)moveNextMethod.Invoke(enumerator, null))
                                    {
                                        object track = currentProp.GetValue(enumerator, null);
                                        if (track != null)
                                        {
                                            Type trackType = track.GetType();
                                            
                                            // Check if this is a DialogueTrackV2 or DialogueClipV2 track
                                            string trackTypeName = trackType.Name;
                                            bool isDialogueTrack = trackTypeName.Contains("DialogueTrackV2") ||
                                                                   trackTypeName.Contains("DialogueClipV2");

                                            if (isDialogueTrack)
                                            {
                                                // Try to get clips via reflection
                                                MethodInfo getClipsMethod = trackType.GetMethod("GetClips");
                                                if (getClipsMethod != null)
                                                {
                                                    object clipsObj = getClipsMethod.Invoke(track, null);
                                                    if (clipsObj != null)
                                                    {
                                                        Type clipsType = clipsObj.GetType();
                                                        MethodInfo clipsEnumeratorMethod = clipsType.GetMethod("GetEnumerator");
                                                        if (clipsEnumeratorMethod != null)
                                                        {
                                                            object clipsEnumerator = clipsEnumeratorMethod.Invoke(clipsObj, null);
                                                            Type clipsEnumeratorType = clipsEnumerator.GetType();
                                                            MethodInfo clipsMoveNextMethod = clipsEnumeratorType.GetMethod("MoveNext");
                                                            PropertyInfo clipsCurrentProp = clipsEnumeratorType.GetProperty("Current");

                                                            while ((bool)clipsMoveNextMethod.Invoke(clipsEnumerator, null))
                                                            {
                                                                object clip = clipsCurrentProp.GetValue(clipsEnumerator, null);
                                                                if (clip != null)
                                                                {
                                                                    Type clipType = clip.GetType();
                                                                    
                                                                    // Read clip.start via reflection
                                                                    PropertyInfo clipStartProp = clipType.GetProperty("start");
                                                                    if (clipStartProp != null)
                                                                    {
                                                                        double clipStart = Convert.ToDouble(clipStartProp.GetValue(clip, null));
                                                                        if (clipStart < earliestDialogueStart)
                                                                        {
                                                                            earliestDialogueStart = clipStart;
                                                                            foundDialogueClip = true;
                                                                        }
                                                                    }
                                                                }
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                    else
                    {
                        Plugin.Log.LogInfo("IntroTimelineSkipper: playableAsset is null");
                    }
                }
                catch (Exception dumpEx)
                {
                    Plugin.Log.LogWarning("IntroTimelineSkipper: Asset reflection dump failed (non-fatal): " + dumpEx.Message);
                }

                // If no dialogue clip found, skip flyby-only timelines to the end with 1s buffer
                if (!foundDialogueClip)
                {
                    double endTarget = Math.Max(0.0, director.duration - 1.05);
                    if (director.duration > 1.5 && director.time < endTarget)
                    {
                        director.time = endTarget;
                        director.Evaluate();
                        Plugin.Log.LogInfo(string.Format(
                            "IntroTimelineSkipper: No dialogue clip found, seeking to endTarget {0:F2}s (duration: {1:F2}s)",
                            endTarget,
                            director.duration
                        ));
                    }
                    return;
                }

                // Calculate target time based on earliest dialogue start with 3.3s lead-in
                double targetTime = Math.Max(0.0, Math.Min(director.duration - 0.05, earliestDialogueStart - 3.3));

                // Only seek if director.duration > targetTime + 0.5 and director.time < targetTime
                if (director.duration > targetTime + 0.5 && director.time < targetTime)
                {
                    director.time = targetTime;
                    director.Evaluate();
                    Plugin.Log.LogInfo(string.Format(
                        "IntroTimelineSkipper: Seeking to {0:F2}s (earliestDialogueStart: {1:F2}s, duration: {2:F2}s)",
                        targetTime,
                        earliestDialogueStart,
                        director.duration
                    ));
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("IntroTimelineSkipper: Error in StartSequencePostfix: " + e);
            }
        }

    }
}