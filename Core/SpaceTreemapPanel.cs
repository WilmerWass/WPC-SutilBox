using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Wpc_SutilBox.Models;
using WpfPanel = System.Windows.Controls.Panel;
using WpfRect = System.Windows.Rect;
using WpfSize = System.Windows.Size;

namespace Wpc_SutilBox.Core;

public sealed class SpaceTreemapPanel : WpfPanel
{
    public const int MaxVisibleItems = 24;
    private const double MinimumVisibleAreaShare = 0.0125;

    public SpaceTreemapPanel()
    {
        ClipToBounds = true;
    }

    protected override WpfSize MeasureOverride(WpfSize availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) ? 480 : availableSize.Width;
        double h = double.IsInfinity(availableSize.Height) ? 340 : availableSize.Height;
        var childSize = new WpfSize(w, h);

        foreach (UIElement child in InternalChildren)
            child.Measure(childSize);

        return new WpfSize(w, h);
    }

    protected override WpfSize ArrangeOverride(WpfSize finalSize)
    {
        if (InternalChildren.Count == 0 || finalSize.Width <= 4 || finalSize.Height <= 4)
            return finalSize;

        var rawItems = new List<(UIElement Element, double Weight)>(InternalChildren.Count);
        double maxPositive = 0;

        foreach (UIElement child in InternalChildren)
        {
            double weight = GetWeight(child);
            if (weight > maxPositive) maxPositive = weight;
            rawItems.Add((child, weight));
        }

        // Ensure zero-byte or still-computing folders remain visible with a small baseline weight
        double fallbackWeight = maxPositive > 0 ? Math.Max(1.0, maxPositive * 0.015) : 1.0;
        var items = rawItems
            .Select(x => (x.Element, Weight: x.Weight > 0 ? x.Weight : fallbackWeight))
            .OrderByDescending(x => x.Weight)
            .ToList();

        var visible = items.Take(MaxVisibleItems).ToList();
        foreach (var hidden in items.Skip(MaxVisibleItems))
            hidden.Element.Arrange(new WpfRect(0, 0, 0, 0));

        double totalWeight = visible.Sum(x => x.Weight);
        double minimumShare = Math.Min(MinimumVisibleAreaShare, 0.5 / visible.Count);
        double proportionalShare = 1 - minimumShare * visible.Count;
        visible = visible
            .Select(x => (x.Element, Weight: minimumShare + proportionalShare * (x.Weight / totalWeight)))
            .ToList();

        var bounds = new WpfRect(0, 0, finalSize.Width, finalSize.Height);
        Squarify(visible, bounds);

        return finalSize;
    }

    private static double GetWeight(UIElement child)
    {
        if (child is not FrameworkElement fe) return 0;
        return fe.DataContext switch
        {
            DiskFolderEntry folder => folder.SizeBytes,
            StorageSnapshotNode node => node.SizeBytes,
            _ => 0
        };
    }

    private static void Squarify(List<(UIElement Element, double Weight)> items, WpfRect bounds)
    {
        if (items.Count == 0 || bounds.Width <= 2 || bounds.Height <= 2)
            return;

        double totalWeight = items.Sum(i => i.Weight);
        if (totalWeight <= 0) totalWeight = items.Count;

        double areaScale = (bounds.Width * bounds.Height) / totalWeight;
        var scaled = items.Select(i => (i.Element, Area: i.Weight * areaScale)).ToList();

        var remainingRect = bounds;
        int index = 0;

        while (index < scaled.Count && remainingRect.Width > 2 && remainingRect.Height > 2)
        {
            double shortSide = Math.Min(remainingRect.Width, remainingRect.Height);
            var row = new List<(UIElement Element, double Area)>();
            double rowSum = 0;
            double bestWorstRatio = double.MaxValue;

            while (index < scaled.Count)
            {
                var candidate = scaled[index];
                double nextSum = rowSum + candidate.Area;
                double worstRatio = ComputeWorstAspectRatio(row, candidate.Area, nextSum, shortSide);

                if (row.Count == 0 || worstRatio <= bestWorstRatio)
                {
                    row.Add(candidate);
                    rowSum = nextSum;
                    bestWorstRatio = worstRatio;
                    index++;
                }
                else
                {
                    break;
                }
            }

            remainingRect = ArrangeRow(row, rowSum, remainingRect);
        }
    }

    private static double ComputeWorstAspectRatio(
        List<(UIElement Element, double Area)> existingRow,
        double candidateArea,
        double sumArea,
        double sideLength)
    {
        if (sideLength <= 0 || sumArea <= 0) return double.MaxValue;

        double s2 = sideLength * sideLength;
        double sum2 = sumArea * sumArea;
        double maxArea = candidateArea;
        double minArea = candidateArea;

        foreach (var item in existingRow)
        {
            if (item.Area > maxArea) maxArea = item.Area;
            if (item.Area < minArea) minArea = item.Area;
        }

        minArea = Math.Max(0.0001, minArea);
        return Math.Max((s2 * maxArea) / sum2, sum2 / (s2 * minArea));
    }

    private static WpfRect ArrangeRow(List<(UIElement Element, double Area)> row, double rowSum, WpfRect rect)
    {
        if (row.Count == 0) return rect;

        const double gap = 2.0;
        bool layHorizontal = rect.Width >= rect.Height;

        if (layHorizontal)
        {
            double stripWidth = Math.Clamp(rowSum / Math.Max(1.0, rect.Height), 1.0, rect.Width);
            double y = rect.Y;

            for (int i = 0; i < row.Count; i++)
            {
                double itemHeight = i == row.Count - 1
                    ? Math.Max(1.0, rect.Bottom - y)
                    : Math.Max(1.0, (row[i].Area / Math.Max(0.0001, rowSum)) * rect.Height);

                var box = new WpfRect(
                    rect.X + gap,
                    y + gap,
                    Math.Max(1.0, stripWidth - gap * 2),
                    Math.Max(1.0, itemHeight - gap * 2));
                row[i].Element.Arrange(box);
                y += itemHeight;
            }

            return new WpfRect(rect.X + stripWidth, rect.Y, Math.Max(0, rect.Width - stripWidth), rect.Height);
        }
        else
        {
            double stripHeight = Math.Clamp(rowSum / Math.Max(1.0, rect.Width), 1.0, rect.Height);
            double x = rect.X;

            for (int i = 0; i < row.Count; i++)
            {
                double itemWidth = i == row.Count - 1
                    ? Math.Max(1.0, rect.Right - x)
                    : Math.Max(1.0, (row[i].Area / Math.Max(0.0001, rowSum)) * rect.Width);

                var box = new WpfRect(
                    x + gap,
                    rect.Y + gap,
                    Math.Max(1.0, itemWidth - gap * 2),
                    Math.Max(1.0, stripHeight - gap * 2));
                row[i].Element.Arrange(box);
                x += itemWidth;
            }

            return new WpfRect(rect.X, rect.Y + stripHeight, rect.Width, Math.Max(0, rect.Height - stripHeight));
        }
    }
}
