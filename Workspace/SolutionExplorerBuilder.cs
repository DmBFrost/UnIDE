using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;

namespace UnIDE.Workspace;

sealed class SolutionExplorerBuilder
{
    static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Library", "Temp", "obj", "bin", "Logs", ".git", "Build", "Builds", ".vs", ".idea"
    };

    public TreeViewItem CreateRootNode(string rootPath)
    {
        var rootNode = CreateDirectoryNode(new DirectoryInfo(rootPath));
        rootNode.IsExpanded = true;
        return rootNode;
    }

    static TreeViewItem CreateDirectoryNode(DirectoryInfo dir)
    {
        var node = new TreeViewItem
        {
            Header = $"📁 {dir.Name}",
            Tag = dir.FullName
        };

        try
        {
            var subDirs = dir.GetDirectories()
                .Where(d => !IgnoredFolders.Contains(d.Name))
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var subDir in subDirs)
                node.Items.Add(CreateDirectoryNode(subDir));

            var files = dir.GetFiles()
                .Where(f => !f.Name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
                node.Items.Add(new TreeViewItem
                {
                    Header = file.Name,
                    Tag = file.FullName
                });
        }
        catch (UnauthorizedAccessException)
        {
            // Skip unreadable directories without crashing the explorer
        }

        return node;
    }
}