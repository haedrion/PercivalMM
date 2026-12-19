using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PercivalMM.Core.Services;

namespace PercivalMM.UI.Views
{
    public partial class FomodWizardWindow : Window
    {
        private readonly FomodPackageConfig _config;
        private int _currentStepIndex;

        public bool ConfirmedInstall { get; private set; }

        public FomodWizardWindow()
        {
            InitializeComponent();
            _config = new FomodPackageConfig();
        }

        public FomodWizardWindow(FomodPackageConfig config)
        {
            InitializeComponent();
            _config = config;
            ModuleTitleText.Text = $"📦 {_config.ModuleName}";
            _currentStepIndex = FindNextVisibleStepIndex(-1, 1);
            RenderCurrentStep();
        }

        private int FindNextVisibleStepIndex(int fromIndex, int direction)
        {
            var flags = FomodParserService.EvaluateActiveFlags(_config);
            int idx = fromIndex + direction;
            while (idx >= 0 && idx < _config.Steps.Count)
            {
                if (FomodParserService.IsStepVisible(_config.Steps[idx], flags))
                    return idx;
                idx += direction;
            }
            return -1;
        }

        private void RenderCurrentStep()
        {
            GroupsContainer.Children.Clear();

            if (_config.Steps.Count == 0 || _currentStepIndex < 0 || _currentStepIndex >= _config.Steps.Count)
            {
                StepSubtitleText.Text = "Ready to install required files";
                BackButton.IsEnabled = false;
                NextOrInstallButton.Content = "✅ Install Mod";
                return;
            }

            var step = _config.Steps[_currentStepIndex];
            StepSubtitleText.Text = $"Step {_currentStepIndex + 1} of {_config.Steps.Count}: {step.Name}";

            BackButton.IsEnabled = FindNextVisibleStepIndex(_currentStepIndex, -1) >= 0;
            bool hasNext = FindNextVisibleStepIndex(_currentStepIndex, 1) >= 0;
            NextOrInstallButton.Content = hasNext ? "Next ▶" : "✅ Install Mod";

            FomodPluginOption? firstOptionToInspect = null;

            foreach (var group in step.Groups)
            {
                var groupBox = new Border
                {
                    Background = Brush.Parse("#18181f"),
                    BorderBrush = Brush.Parse("#27272a"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8)
                };

                var groupStack = new StackPanel { Spacing = 6 };
                string ruleLabel = group.Type switch
                {
                    "SelectExactlyOne" => "Choose one",
                    "SelectAtMostOne" => "Choose up to one",
                    "SelectAtLeastOne" => "Choose one or more",
                    "SelectAll" => "All included",
                    _ => "Choose any"
                };

                groupStack.Children.Add(new TextBlock
                {
                    Text = $"{group.Name}  ({ruleLabel})",
                    FontSize = 12.5,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brush.Parse("#f97316")
                });

                bool isSingleChoice = group.Type.Equals("SelectExactlyOne", StringComparison.OrdinalIgnoreCase) ||
                                      group.Type.Equals("SelectAtMostOne", StringComparison.OrdinalIgnoreCase);
                string radioGroupName = $"grp_{_currentStepIndex}_{group.GetHashCode()}";

                foreach (var opt in group.Options)
                {
                    firstOptionToInspect ??= opt;
                    if (opt.IsSelected && firstOptionToInspect != null && !firstOptionToInspect.IsSelected)
                        firstOptionToInspect = opt;

                    string label = opt.TypeName.Equals("Recommended", StringComparison.OrdinalIgnoreCase)
                        ? $"{opt.Name}  ★"
                        : opt.Name;

                    if (isSingleChoice)
                    {
                        var rb = new RadioButton
                        {
                            Content = label,
                            GroupName = radioGroupName,
                            IsChecked = opt.IsSelected,
                            IsEnabled = opt.IsEnabled && !group.Type.Equals("SelectAll", StringComparison.OrdinalIgnoreCase),
                            Foreground = Brush.Parse(opt.IsEnabled ? "#f4f4f5" : "#71717a"),
                            FontSize = 12
                        };

                        rb.IsCheckedChanged += (_, _) =>
                        {
                            if (rb.IsChecked == true)
                            {
                                foreach (var sibling in group.Options) sibling.IsSelected = false;
                                opt.IsSelected = true;
                                InspectOption(opt);
                                UpdateNavButtons();

                            }
                        };
                        rb.PointerEntered += (_, _) => InspectOption(opt);
                        groupStack.Children.Add(rb);
                    }
                    else
                    {
                        var cb = new CheckBox
                        {
                            Content = label,
                            IsChecked = opt.IsSelected,
                            IsEnabled = opt.IsEnabled && !group.Type.Equals("SelectAll", StringComparison.OrdinalIgnoreCase),
                            Foreground = Brush.Parse(opt.IsEnabled ? "#f4f4f5" : "#71717a"),
                            FontSize = 12
                        };

                        cb.IsCheckedChanged += (_, _) =>
                        {
                            opt.IsSelected = cb.IsChecked == true;
                            InspectOption(opt);
                            UpdateNavButtons();

                        };
                        cb.PointerEntered += (_, _) => InspectOption(opt);
                        groupStack.Children.Add(cb);
                    }
                }

                groupBox.Child = groupStack;
                GroupsContainer.Children.Add(groupBox);
            }

            if (firstOptionToInspect != null)
                InspectOption(firstOptionToInspect);
        }
        private void UpdateNavButtons()
        {
            BackButton.IsEnabled = FindNextVisibleStepIndex(_currentStepIndex, -1) >= 0;
            bool hasNext = FindNextVisibleStepIndex(_currentStepIndex, 1) >= 0;
            NextOrInstallButton.Content = hasNext ? "Next ▶" : "✅ Install Mod";
        }

        private void InspectOption(FomodPluginOption opt)
        {
            OptionTitleText.Text = opt.Name;
            OptionBadgeText.Text = $"Status: {opt.TypeName}";
            OptionDescriptionText.Text = string.IsNullOrWhiteSpace(opt.Description)
                ? "No additional description provided by the mod author."
                : opt.Description;

            string? imgPath = FomodParserService.ResolvePreviewImageFullPath(_config, opt.ImageRelativePath);
            if (!string.IsNullOrEmpty(imgPath) && File.Exists(imgPath))
            {
                try
                {
                    using var fs = File.OpenRead(imgPath);
                    OptionPreviewImage.Source = new Bitmap(fs);
                    NoPreviewText.IsVisible = false;
                    return;
                }
                catch { }
            }

            OptionPreviewImage.Source = null;
            NoPreviewText.IsVisible = true;
        }

        private void OnRecommendedClicked(object? sender, RoutedEventArgs e)
        {
            FomodParserService.ApplyRecommendedPreset(_config);
            RenderCurrentStep();
        }

        private void OnBackClicked(object? sender, RoutedEventArgs e)
        {
            int prev = FindNextVisibleStepIndex(_currentStepIndex, -1);
            if (prev >= 0)
            {
                _currentStepIndex = prev;
                RenderCurrentStep();
            }
        }

        private void OnNextOrInstallClicked(object? sender, RoutedEventArgs e)
        {
            int next = FindNextVisibleStepIndex(_currentStepIndex, 1);
            if (next >= 0)
            {
                _currentStepIndex = next;
                RenderCurrentStep();
            }
            else
            {
                ConfirmedInstall = true;
                Close(true);
            }
        }

        private void OnCancelClicked(object? sender, RoutedEventArgs e)
        {
            ConfirmedInstall = false;
            Close(false);
        }
    }
}
