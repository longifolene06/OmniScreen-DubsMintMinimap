// AI 辅助生成
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace OmniScreenDubsMintMinimap
{
    /// <summary>
    /// 独立浮动提示窗（模仿原版 Lesson_Note 暖色教程卡片外观与平滑淡入/淡出动画，但不并入原版 Tutor 系统）：
    /// - 首次检测到网页端小地图连接且游戏内小地图处于打开状态时，贴合在游戏内小地图上弹出；
    /// - 告知玩家如何关闭游戏内小地图（关闭后副屏仍持续更新），含“不再显示”复选框与“我知道了”按钮；
    /// - 点击“我知道了”或玩家自行关闭游戏内小地图后，平滑淡出并自动移除。
    /// </summary>
    public sealed class Window_HideMinimapTip : Window
    {
        private const float CardWidth = 332f;
        private const float InnerPad = 12f;
        private const float FadeInDuration = 0.4f;
        private const float FadeOutDuration = 0.65f;
        private const float MinShowDelaySeconds = 0.6f;

        private static readonly Color TutorFillColor = new Color(133f / 255f, 85f / 255f, 44f / 255f, 0.96f);
        private static readonly Color TutorBorderColor = new Color(176f / 255f, 139f / 255f, 61f / 255f, 1f);
        private static readonly Color ButtonBgColor = new Color(92f / 255f, 58f / 255f, 30f / 255f, 0.96f);
        private static readonly Color ButtonHoverColor = new Color(118f / 255f, 76f / 255f, 40f / 255f, 0.98f);

        private static bool _shownThisSession;
        private static float _firstEligibleRealtime = -1f;
        private static Texture2D _minimapIcon;
        private static bool _iconResolved;

        private readonly float _openedRealtime;
        private float _fadeOutStartRealtime = -1f;
        private bool _dontShowAgain;
        private bool _persistedSuppression;
        private float _computedHeight = 172f;
        private Rect _lastValidRect;
        private bool _hasLastValidRect;

        public override Vector2 InitialSize => new Vector2(CardWidth, _computedHeight);
        protected override float Margin => 0f;

        private bool IsFadingOut => _fadeOutStartRealtime >= 0f;

        public Window_HideMinimapTip()
        {
            _openedRealtime = Time.realtimeSinceStartup;
            _dontShowAgain = OmniScreenDubsMintMinimapMod.Settings != null &&
                             OmniScreenDubsMintMinimapMod.Settings.SuppressHideMinimapHint;

            doWindowBackground = false;
            drawShadow = false;
            forcePause = false;
            absorbInputAroundWindow = false;
            preventCameraMotion = false;
            closeOnCancel = false;
            closeOnAccept = false;
            focusWhenOpened = false;
            doCloseButton = false;
            doCloseX = false;
            draggable = false;
            resizeable = false;
            onlyOneOfTypeAllowed = true;
            drawInScreenshotMode = false;
            layer = WindowLayer.SubSuper;

            _computedHeight = ComputeCardHeight();
        }

        /// <summary>
        /// 由主线程轮询调用：当检测到网页端连接、处于殖民地地图、玩家未关闭提示且游戏内小地图正处于开启态时弹出。
        /// </summary>
        public static void TryShowOnWebConnect()
        {
            if (_shownThisSession)
                return;

            ODMMSettings settings = OmniScreenDubsMintMinimapMod.Settings;
            if (settings != null && settings.SuppressHideMinimapHint)
                return;

            if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null || Find.WindowStack == null)
                return;

            try
            {
                if (WorldRendererUtility.WorldSelected)
                    return;
            }
            catch
            {
                return;
            }

            bool hasRect = OmniScreenSoftBridge.TryGetInGameMinimapState(out bool isOpen, out _);
            if (!isOpen || !hasRect)
                return;

            float now = Time.realtimeSinceStartup;
            if (_firstEligibleRealtime < 0f)
            {
                _firstEligibleRealtime = now;
                return;
            }

            if (now - _firstEligibleRealtime < MinShowDelaySeconds)
                return;

            _shownThisSession = true;
            if (!Find.WindowStack.IsOpen<Window_HideMinimapTip>())
            {
                Find.WindowStack.Add(new Window_HideMinimapTip());
                try
                {
                    SoundDefOf.TutorMessageAppear.PlayOneShotOnCamera();
                }
                catch
                {
                }
            }
        }

        protected override void SetInitialSizeAndPosition()
        {
            _computedHeight = ComputeCardHeight();
            windowRect = ComputeAnchoredRect(_computedHeight);
            _lastValidRect = windowRect;
            _hasLastValidRect = true;
        }

        public override void WindowUpdate()
        {
            base.WindowUpdate();

            if (!IsFadingOut)
            {
                // 若玩家在阅读提示期间主动关掉了游戏内小地图，模仿原版教程自动触发温和淡出
                OmniScreenSoftBridge.TryGetInGameMinimapState(out bool isOpen, out _);
                if (!isOpen)
                {
                    BeginFadeOut();
                }
            }
            else if (Time.realtimeSinceStartup - _fadeOutStartRealtime >= FadeOutDuration)
            {
                Close(doCloseSound: false);
            }
        }

        public override void WindowOnGUI()
        {
            if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null)
                return;

            try
            {
                if (WorldRendererUtility.WorldSelected)
                    return;
            }
            catch
            {
                return;
            }

            if (!IsFadingOut)
            {
                windowRect = ComputeAnchoredRect(_computedHeight);
                _lastValidRect = windowRect;
                _hasLastValidRect = true;
            }
            else if (_hasLastValidRect)
            {
                windowRect = _lastValidRect;
            }

            base.WindowOnGUI();
        }

        public override void DoWindowContents(Rect inRect)
        {
            float alpha = ComputeAlpha();
            if (alpha <= 0.005f)
                return;

            Color prevColor = GUI.color;
            GameFont prevFont = Text.Font;
            TextAnchor prevAnchor = Text.Anchor;

            try
            {
                // 1. 仿原版 Lesson_Note 暖色调教程背景与双像素金边（带整体平滑淡入/淡出透明通道）
                Rect shadowRect = new Rect(inRect.x + 2f, inRect.y + 3f, inRect.width, inRect.height);
                GUI.color = new Color(0f, 0f, 0f, 0.35f * alpha);
                GUI.DrawTexture(shadowRect, BaseContent.WhiteTex);

                GUI.color = new Color(TutorFillColor.r, TutorFillColor.g, TutorFillColor.b, TutorFillColor.a * alpha);
                GUI.DrawTexture(inRect, BaseContent.WhiteTex);

                GUI.color = new Color(TutorBorderColor.r, TutorBorderColor.g, TutorBorderColor.b, alpha);
                Widgets.DrawBox(inRect, 2);

                GUI.color = new Color(1f, 1f, 1f, alpha);
                Rect inner = inRect.ContractedBy(InnerPad);
                float curY = inner.y;

                // 2. 标题栏（附原版 MinimapToggle 图标，方便玩家一眼对应右下角按钮）
                Texture2D icon = GetMinimapToggleIcon();
                float titleX = inner.x;
                if (icon != null)
                {
                    Rect iconRect = new Rect(inner.x, curY + 2f, 20f, 20f);
                    GUI.DrawTexture(iconRect, icon);
                    titleX += 26f;
                }

                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.MiddleLeft;
                string titleText = "ODMM_Hint_Title".Translate();
                Rect titleRect = new Rect(titleX, curY, inner.xMax - titleX, 24f);
                GUI.color = new Color(1f, 0.96f, 0.86f, alpha);
                Widgets.Label(titleRect, titleText);

                curY += 26f;
                GUI.color = new Color(TutorBorderColor.r, TutorBorderColor.g, TutorBorderColor.b, 0.55f * alpha);
                Widgets.DrawLineHorizontal(inner.x, curY, inner.width);
                curY += 8f;

                // 3. 正文说明
                GUI.color = new Color(1f, 1f, 1f, alpha);
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.UpperLeft;
                string bodyText = "ODMM_Hint_Body".Translate();
                float bodyHeight = Text.CalcHeight(bodyText, inner.width);
                Rect bodyRect = new Rect(inner.x, curY, inner.width, bodyHeight);
                Widgets.Label(bodyRect, bodyText);
                curY += bodyHeight + 10f;

                // 4. 底部交互区：左侧“不再显示”复选框 + 右侧“我知道了”按钮
                float footerHeight = 28f;
                Rect footerRect = new Rect(inner.x, curY, inner.width, footerHeight);

                float btnWidth = 96f;
                Rect btnRect = new Rect(footerRect.xMax - btnWidth, footerRect.y, btnWidth, footerHeight);
                Rect checkRowRect = new Rect(footerRect.x, footerRect.y + 2f, footerRect.width - btnWidth - 8f, 24f);

                // 复选框（淡出期间锁定交互，仅保留视觉）
                bool prevCheck = _dontShowAgain;
                Rect boxRect = new Rect(checkRowRect.x, checkRowRect.y, 24f, 24f);
                Rect checkLabelRect = new Rect(boxRect.xMax + 4f, checkRowRect.y, Mathf.Max(20f, checkRowRect.width - 28f), 24f);

                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.DrawTexture(boxRect, _dontShowAgain ? Widgets.CheckboxOnTex : Widgets.CheckboxOffTex);
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(checkLabelRect, "ODMM_Hint_DontShowAgain".Translate());
                if (!IsFadingOut && Widgets.ButtonInvisible(checkRowRect))
                {
                    _dontShowAgain = !_dontShowAgain;
                    if (_dontShowAgain != prevCheck)
                    {
                        (_dontShowAgain ? SoundDefOf.Checkbox_TurnedOn : SoundDefOf.Checkbox_TurnedOff).PlayOneShotOnCamera();
                    }
                }

                // “我知道了”按钮
                bool hoverBtn = !IsFadingOut && Mouse.IsOver(btnRect);
                Color btnFill = hoverBtn ? ButtonHoverColor : ButtonBgColor;
                GUI.color = new Color(btnFill.r, btnFill.g, btnFill.b, btnFill.a * alpha);
                GUI.DrawTexture(btnRect, BaseContent.WhiteTex);
                GUI.color = new Color(TutorBorderColor.r, TutorBorderColor.g, TutorBorderColor.b, alpha);
                Widgets.DrawBox(btnRect, 1);

                GUI.color = new Color(1f, 0.97f, 0.88f, alpha);
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(btnRect, "ODMM_Hint_GotIt".Translate());

                if (!IsFadingOut && Widgets.ButtonInvisible(btnRect))
                {
                    SoundDefOf.Click.PlayOneShotOnCamera();
                    PersistSuppressionIfChecked();
                    BeginFadeOut();
                }
            }
            finally
            {
                GUI.color = prevColor;
                Text.Font = prevFont;
                Text.Anchor = prevAnchor;
            }
        }

        public override void PreClose()
        {
            base.PreClose();
            PersistSuppressionIfChecked();
        }

        private void BeginFadeOut()
        {
            if (!IsFadingOut)
            {
                _fadeOutStartRealtime = Time.realtimeSinceStartup;
            }
        }

        private void PersistSuppressionIfChecked()
        {
            if (_persistedSuppression || !_dontShowAgain)
                return;

            ODMMSettings settings = OmniScreenDubsMintMinimapMod.Settings;
            if (settings == null)
                return;

            _persistedSuppression = true;
            settings.SuppressHideMinimapHint = true;
            try
            {
                settings.Write();
            }
            catch
            {
            }
        }

        private float ComputeAlpha()
        {
            float now = Time.realtimeSinceStartup;
            float fadeIn = Mathf.Clamp01((now - _openedRealtime) / FadeInDuration);
            if (!IsFadingOut)
                return fadeIn;

            float elapsedOut = now - _fadeOutStartRealtime;
            float fadeOut = 1f - Mathf.Clamp01(elapsedOut / FadeOutDuration);
            return fadeIn * fadeOut;
        }

        private float ComputeCardHeight()
        {
            GameFont prev = Text.Font;
            try
            {
                Text.Font = GameFont.Small;
                string bodyText = "ODMM_Hint_Body".Translate();
                float bodyHeight = Text.CalcHeight(bodyText, CardWidth - InnerPad * 2f);
                // top pad + title(26) + divider(8) + body + gap(10) + footer(28) + bottom pad
                return Mathf.Ceil(InnerPad * 2f + 26f + 8f + bodyHeight + 10f + 28f);
            }
            finally
            {
                Text.Font = prev;
            }
        }

        private static Rect ComputeAnchoredRect(float height)
        {
            float x;
            float y;
            if (OmniScreenSoftBridge.TryGetInGameMinimapState(out _, out Rect mmRect) && mmRect.width > 10f && mmRect.height > 10f)
            {
                // 直接锚定在游戏内小地图区域中央偏上位置，让玩家一眼对应正在开启的小地图
                x = mmRect.center.x - CardWidth * 0.5f;
                y = mmRect.y + 28f;
            }
            else
            {
                x = UI.screenWidth - CardWidth - 40f;
                y = 60f;
            }

            float maxX = Mathf.Max(12f, UI.screenWidth - CardWidth - 12f);
            float maxY = Mathf.Max(12f, UI.screenHeight - height - 52f);
            x = Mathf.Clamp(x, 12f, maxX);
            y = Mathf.Clamp(y, 12f, maxY);
            return new Rect(Mathf.Round(x), Mathf.Round(y), CardWidth, height);
        }

        private static Texture2D GetMinimapToggleIcon()
        {
            if (!_iconResolved)
            {
                _iconResolved = true;
                try
                {
                    _minimapIcon = ContentFinder<Texture2D>.Get("MMinimap/UI/MinimapToggle", false);
                }
                catch
                {
                    _minimapIcon = null;
                }
            }
            return _minimapIcon;
        }
    }
}
