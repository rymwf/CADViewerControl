// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Load
{
    /// <summary>
    /// DXF styles often use English family names while Windows exposes localized names.
    /// </summary>
    internal static class FontFamilyAliases
    {
        internal static readonly string[][] Groups =
        [
            ["SimSun", "宋体"],
            ["NSimSun", "新宋体"],
            ["FangSong", "仿宋"],
            ["KaiTi", "楷体"],
            ["SimHei", "黑体"],
            ["Microsoft YaHei", "Microsoft YaHei UI", "微软雅黑", "微软雅黑 UI"],
            ["MingLiU", "細明體"],
            ["PMingLiU", "新細明體"]
        ];
    }
}
