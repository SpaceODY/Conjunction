using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Conjunction.Launcher
{
    /// <summary>The ODY wordmark with a living halo. Still when Windows "Animation effects" is off.</summary>
    public partial class OdyMark : UserControl
    {
        public OdyMark()
        {
            InitializeComponent();
            Loaded += (s, e) => { SystemParameters.StaticPropertyChanged += OnSystemChanged; Apply(); };
            Unloaded += (s, e) => { SystemParameters.StaticPropertyChanged -= OnSystemChanged; Stop(); };
        }

        static bool MotionAllowed => SystemParameters.ClientAreaAnimation;

        void OnSystemChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) Dispatcher.BeginInvoke(new Action(Apply));
        }

        void Apply()
        {
            Stop();
            if (!MotionAllowed) return;
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            // breathe: a slow rise and fall of the halo, about one breath every 6 s
            var breathe = new DoubleAnimation(0.35, 0.9, TimeSpan.FromSeconds(3)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };
            // drift: the blue band crosses the halo, then rests a while before the next pass
            var drift = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(9) };
            drift.KeyFrames.Add(new DiscreteDoubleKeyFrame(-1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            drift.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.5)), ease));
            drift.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(9))));
            var bloom = new DoubleAnimation(0.2, 0.6, TimeSpan.FromSeconds(3)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };
            Timeline.SetDesiredFrameRate(bloom, 30); Timeline.SetDesiredFrameRate(breathe, 30); Timeline.SetDesiredFrameRate(drift, 30);
            Halo.BeginAnimation(OpacityProperty, breathe);
            Bloom.BeginAnimation(OpacityProperty, bloom);
            Drift.BeginAnimation(TranslateTransform.XProperty, drift);
        }

        void Stop()
        {
            Halo.BeginAnimation(OpacityProperty, null);
            Bloom.BeginAnimation(OpacityProperty, null);
            Drift.BeginAnimation(TranslateTransform.XProperty, null);
        }
    }
}
