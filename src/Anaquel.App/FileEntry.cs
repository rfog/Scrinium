using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using Scrinium.Core;

namespace Anaquel
{
    /// <summary>One row of the file list: a file or a folder, with the texts and the icon the list shows for it.</summary>
    internal sealed class FileEntry : INotifyPropertyChanged
    {
        ImageSource _thumbnail;

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>The first page or the cover (PDF and ePub, in the icon view), once loaded; the icon until then.</summary>
        public ImageSource Thumbnail
        {
            get { return _thumbnail; }
            set
            {
                if (ReferenceEquals(_thumbnail, value)) return;
                _thumbnail = value;
                var handler = PropertyChanged;
                if (handler != null) { handler(this, new PropertyChangedEventArgs(nameof(Thumbnail))); handler(this, new PropertyChangedEventArgs(nameof(HasThumbnail))); }
            }
        }

        public bool HasThumbnail { get { return _thumbnail != null; } }

        /// <summary>Already asked for its thumbnail in this listing (it has none, or it is shown).</summary>
        public bool ThumbnailAsked { get; set; }

        public string Name { get; private set; }
        public string FullPath { get; private set; }
        public bool IsFolder { get; private set; }
        public DateTime Modified { get; private set; }
        public long Size { get; private set; }
        public string TypeText { get; private set; }
        public Geometry Icon { get; private set; }
        public Brush IconBrush { get; private set; }

        /// <summary>The name: what accessibility tools and type-to-find read for a row.</summary>
        public override string ToString() { return Name; }

        public string ModifiedText { get { return Modified == DateTime.MinValue ? "" : Modified.ToString("g", CultureInfo.CurrentCulture); } }
        public string SizeText { get { return IsFolder ? "" : FormatSize(Size); } }

        public static FileEntry From(FileSystemInfo info)
        {
            var folder = info is DirectoryInfo;
            var extension = folder ? "" : Path.GetExtension(info.Name).ToLowerInvariant();
            var kind = KindOf(folder, extension);
            DateTime modified;
            try { modified = info.LastWriteTime; } catch (Exception) { modified = DateTime.MinValue; }
            long size = 0;
            try { if (!folder) size = ((FileInfo)info).Length; } catch (Exception) { }
            return new FileEntry
            {
                Name = info.Name, FullPath = info.FullName, IsFolder = folder, Modified = modified, Size = size,
                TypeText = kind.Description, Icon = GeometryOf(kind), IconBrush = BrushOf(kind.Rgb),
            };
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1048576.0).ToString("0.#", CultureInfo.CurrentCulture) + " MB";
            return (bytes / 1073741824.0).ToString("0.##", CultureInfo.CurrentCulture) + " GB";
        }

        // ---- icons: the table shared with the Mac (FileKinds); each icon is one frozen path, made once and shared by every row ----

        static readonly ConcurrentDictionary<string, Geometry> Geometries = new ConcurrentDictionary<string, Geometry>(StringComparer.Ordinal);
        static readonly ConcurrentDictionary<int, Brush> IconBrushes = new ConcurrentDictionary<int, Brush>();

        static Geometry GeometryOf(FileKinds.Kind kind) =>
            Geometries.GetOrAdd(kind.Icon, _ => { var geometry = Geometry.Parse(kind.Path); geometry.Freeze(); return geometry; });

        static Brush BrushOf(int rgb) =>
            IconBrushes.GetOrAdd(rgb, _ => { var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); brush.Freeze(); return brush; });

        static FileKinds.Kind KindOf(bool folder, string extension) => FileKinds.Of(folder, extension);
    }
}
