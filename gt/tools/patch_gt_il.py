# -*- coding: utf-8 -*-
"""
GT Designer 汉化 —— IL 重写版（推荐）
======================================
与 patch_gt.py（二进制等长替换）的区别：

    patch_gt.py    直接改字节，中文必须塞进原有长度，尾部补空格
    patch_gt_il.py 用 Mono.Cecil 重写 IL 里的 ldstr 操作数，
                   字符串占几位就几位，不留空格，也不受长度限制

安全性依据不是猜测，而是从 IL 结构判定：
  只替换那些「仅用于显示」的字符串 —— 反编译后，它们的 ldstr
  后面跟的是 set_Text / set_ToolTip / set_Label 之类的调用，
  且在整个程序里没有第二处被用作比较（CompareString）、
  XML 属性名（WriteAttributeString）或控件名（set_Name）。

注意：以下三个词**已实测排除**（改了会让 vMix 抛出 NullReferenceException，
因为程序同时把它们当查表用的 key，形如 Me.Controls("Location")）：
        Dimensions / Location / Rotate / Rectangle

用法：
    python patch_gt_il.py            # 生成 GT/GTDesigner.exe
    python patch_gt_il.py --dry-run  # 只统计会改多少条
"""
import argparse
import os
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(HERE, 'GT', 'GTDesigner.exe.orig')
DST = os.path.join(HERE, 'GT', 'GTDesigner.exe')
CECIL = os.path.join(HERE, 'tools', 'lib', 'Mono.Cecil.dll')

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import _cecil  # noqa: E402  (加载 Cecil，兼治 0x80131515)

# 界面字体：原来用 Segoe UI，中文没有对应字形会回落到宋体，小字号下发虚。
# 换成微软雅黑后笔画清楚得多（实测 33 处，布局没有错位）。
FONTS = ('Segoe UI', 'Microsoft Sans Serif', 'Tahoma')
FONT_TO = '微软雅黑'

# ── 判定"这句话是给人看的，还是给程序查表用的" ──────────────────────
# 依据是 ldstr 后面紧跟的那个调用：落在 set_Text / set_Label 上的才是界面文字；
# 落在 GetProperty / set_Name / Compare 上的，改了就等于改它的身份，功能失效。
#
# 全局词表替换踩过的坑（本版已修）：
#   Anchor     样式面板 GetProperty("Anchor") → 查不到锚点属性，静默失效
#   Text       frmTextInput 用 CallByName(obj, "Text") → 文本输入窗口打不开
#   Theme      My.Settings 的键 → 旧配置读不到
#   Location / Dimensions / Rotate   GetProperty 键（以前只靠 GROUP_TERMS 绕开）
DISPLAY_SINKS = {
    # C1Ribbon
    'RibbonButton::set_Text', 'RibbonGroup::set_Text', 'RibbonTab::set_Text',
    'RibbonMenu::set_Text', 'RibbonLabel::set_Text', 'RibbonSplitButton::set_Text',
    'RibbonGallery::set_Text', 'RibbonGalleryItem::set_Text',
    'RibbonComboBox::set_Label', 'RibbonComboBox::set_Text',
    'RibbonControlHost::set_Text', 'RibbonApplicationMenu::set_Text',
    'RibbonItem::set_ToolTip', 'RibbonItem::set_ToolTipText',
    'RibbonItemCollection::Add', 'RibbonGalleryItemCollection::Add',
    # WinForms
    'ToolTip::SetToolTip', 'ToolStripItem::set_Text', 'ToolStripItemCollection::Add',
    'Label::set_Text', 'Form::set_Text', 'ColumnHeader::set_Text',
    'ListViewItem/ListViewSubItemCollection::Add', 'FileDialog::set_Filter',
    # GraphicsUI
    'UIButton::set_Text', 'ButtonBase::set_Text', 'UITrackTextBar::set_Label',
    # UITrackTextBar 的标题文字（ConfigureTrackbar 的 name 参数 → set_Label）
    'UIEffectsManager::ConfigureTrackbar',
    # 撤销/重做动作名：只显示在撤销按钮的提示里，改中文不影响任何逻辑
    'UIManagerBase::CreateUndo', 'UIManagerBase::AddUndo', 'UIManagerBase::BeginUndo',
    'UIManagerBase::CreateUndoXML', 'UIManagerBase::BeginAnimationUndo',
    'UIManagerBase::AddAnimationUndo', 'GraphicsEditorUndo::Begin',
    # 异常文案
    'GraphicsException::.ctor',
}

# 这些落点上的字符串是身份，不是文字。命中即一律跳过。
IDENTITY_SINKS = {
    'RibbonItem::set_Name', 'RibbonGroup::set_Name', 'RibbonTab::set_Name',
    'ToolStripItem::set_Name', 'Control::set_Name', 'TextBox::set_Text',
    'Control::set_Text', 'Control::DoDragDrop',
    'GraphicsProperties::GetProperty', 'GraphicsProperties::SetProperty',
    'ApplicationSettingsBase::get_Item', 'ApplicationSettingsBase::set_Item',
    'FileDialog::set_DefaultExt', 'RibbonToggleButton::set_ToggleGroupName',
    'String::StartsWith', 'String::EndsWith',
    'GraphicsLogging::WriteError', 'UIHelper::ShowError',
    'UIAnimationsManager::SelectTransition', 'RibbonColorPalette::Clone',
    'ResourceManager::GetObject', 'Resources::get_rotate16', 'Resources::get_rotate32',
    'ArgumentException::.ctor', 'MyProject::get_Application',
}

# 这些字符串程序会拿自己的字面量去比较（如 If 描边样式.Text = "Dash Dot"）。
# 只要"显示"和"比较"两侧一起翻，行为完全不变 —— 现有版本就是这么跑的，实测正常。
# 只翻一侧必然坏，所以要么全翻，要么全不翻。
SELF_CONSISTENT = {'Solid', 'Dash', 'Dot', 'Dash Dot', 'Dash Dot Dot', 'Play'}

# 词表里有、但绝不能改的：CallByName / Reflection 用的属性名。
NEVER = {'Text'}

# 同时是"属性名"和"标签文字"的词：GetProperty 那侧必须留英文，标签那侧要翻。
# 这些词在别处被当键用（used_as_key），走不到"无落点也算显示"的分支，只能点名放行。
FORCE_TERMS = {'Feather'}

# 判断"这句被拿去查表/比较了"时认的调用名
COMPARE_METHODS = ('Compare', 'CompareString', 'op_Equality', 'Equals', 'CallByName',
                   'GetProperty', 'SetProperty', 'DoDragDrop', 'SelectSingleNode',
                   'SelectNodes', 'GetElementsByTagName')

# 英文 -> 中文
# 收录标准：IL 里只用于 set_Text / set_ToolTip / set_Label，
# 且不参与字符串比较、不作为 XML 属性名、不作为控件 Name。
TERMS = {
    # ── 标签页 / 菜单 ──
    'File': '文件', 'Menu': '菜单', 'Help': '帮助', 'Options': '选项',
    'Recent': '最近', 'Theme': '主题', 'Timing': '时间', 'Advanced': '高级',
    'Gallery': '图库', 'Log': '日志', 'Waiting': '等待中', 'OK': '确定',
    'Home': '主页', 'Styles': '样式', 'Format': '格式', 'Data': '数据',
    'Clipboard': '剪贴板', 'Font': '字体', 'Arrange': '排列',
    'Basic': '基础样式', 'GT Designer': 'GT 设计器',

    # ── 文件 / 编辑 ──
    'Open': '打开', 'Save': '保存', 'Save As': '另存为', 'New': '新建',
    'New Document': '新建文档', 'Untitled': '未命名',
    'Cut': '剪切', 'Copy': '复制', 'Paste': '粘贴',
    'Undo': '撤销', 'Redo': '重做', 'Apply': '应用', 'Cancel': '取消',
    'Browse': '浏览', 'Copy To': '复制到',
    'Export PNG': '导出 PNG', 'Import PSD': '导入 PSD',
    'Picture Change': '更换图片',

    # ── 对齐 ──
    'Align': '对齐', 'Align Left': '左对齐', 'Align Center': '居中对齐',
    'Align Right': '右对齐', 'Align Top': '顶部对齐',
    'Align Middle': '垂直居中', 'Align Bottom': '底部对齐',
    'Align Lock': '锁定对齐',

    # ── 图层 / 顺序 ──
    'Dock': '停靠', 'Create Group Layer': '创建组合图层',
    'Add New Layer': '新建图层', 'Delete Layer': '删除图层',
    'Delete layer ': '删除图层 ', 'Delete Selected Layer': '删除所选图层',
    'Bring Forward': '上移一层', 'Send Backward': '下移一层',
    'Bring To Front': '置于顶层', 'Send To Back': '置于底层',
    'Group': '分组', 'Hidden': '隐藏',
    'Wraps selected objects into a new Layer': '把所选对象包进新图层',
    'Document must have at least 1 Layer': '文档至少需要一个图层',

    # ── 尺寸 / 坐标 ──
    'Size Mode': '尺寸模式', 'Image SizeMode': '图像尺寸模式',
    'Thickness': '厚度', 'Width': '宽度',
    'Height': '高度', 'Position': '位置',
    'Radius': '半径', 'Angle': '角度', 'Scale X': 'X 缩放', 'Scale Y': 'Y 缩放',
    'Wrap': '平铺', 'Wrap X': 'X 平铺', 'Wrap Y': 'Y 平铺',
    'Bounding': '包围', 'Geometry': '几何',
    'X': 'X 轴', 'Y': 'Y 轴', 'Z': 'Z 轴',
    'Horizontal': '水平', 'Vertical': '垂直',
    'Left': '左', 'Right': '右', 'Top': '顶部', 'Bottom': '底部',

    # ── 对象类型 ──
    'Rectangle': '矩形',
    'Ellipse': '椭圆', 'Triangle': '任意三角形',
    'RightTriangle': '直角三角形', 'Image': '图像', 'Picture': '图片',
    'Text': '文本', 'Text3D': '3D 文本', 'TextBlock': '文本框',
    'Ticker': '滚动字幕', 'QRCode': '二维码', 'Clock': '时钟',
    'Plane': '平面', 'Button': '按钮', 'Storyboard': '分镜',
    'Animation': '动画', 'Animations': '动画',

    # ── 属性面板 ──
    'Alpha': '透明度', 'Opacity': '不透明度', 'Color': '颜色',
    'Fill': '填充', 'Stroke': '描边', 'Effects': '效果',
    'Duration': '时长', 'Delay': '延迟', 'Direction': '方向',
    'Style': '样式', 'Type': '类型', 'Depth': '深度',
    'Crop': '裁剪', 'Mask': '蒙版', 'Shadow': '阴影', 'Feather': '羽化',
    'Reflection': '倒影', 'Skew': '倾斜',
    'Transparent': '透明', 'Gradient': '渐变', 'Anchor': '锚点',
    'Speed': '速度', 'Reverse': '反向', 'Axis': '轴向',
    'Corners': '拐角', 'Compositing Mode': '混合模式',

    # ── 填充 / 描边细节 ──
    'Edit Fill': '编辑填充', 'Edit Fill Brush': '编辑填充画笔',
    'Edit Stroke': '编辑描边', 'Edit Stroke/Outline Brush': '编辑描边画笔',
    'Corner Style': '拐角样式', 'Stroke Style': '描边样式',
    'Stroke Thickness': '描边粗细', 'Color Alpha': '颜色透明度',
    'Gradient Editor': '渐变编辑器', 'Add Stop': '添加色标',
    'Remove Stop': '删除色标', 'Dash Dot': '点划线',
    'Dash Dot Dot': '双点划线', 'More Colors...': '更多颜色…',
    'Glow Small': '小光晕', 'Glow Medium': '中光晕', 'Glow Large': '大光晕',
    'Texture Flip': '纹理翻转',

    # ── 圆角预设 ──
    'Bottom Left Sharp': '左下直角', 'Bottom Left Smooth': '左下圆角',
    'Bottom Right Sharp': '右下直角', 'Bottom Right Smooth': '右下圆角',
    'Bottom Sharp': '底边直角', 'Bottom Smooth': '底边圆角',
    'Top Sharp': '顶边直角', 'Top Smooth': '顶边圆角',

    # ── 文本 ──
    'Font Size': '字号', 'Line Spacing': '行距', 'Line Spacing %': '行距 %',
    'Text Input': '文本输入', 'Text Effects': '文本效果',
    'Text AutoSize': '文本自动缩放', 'Text HAlign': '文本水平对齐',
    'Text VAlign': '文本垂直对齐', 'Text RTL': '文本从右到左',
    'Text Uppercase': '文本大写', 'Text WordWrap': '文本自动换行',
    'Format text as all Uppercase': '全部转为大写',
    'Enable/disable Word Wrapping': '开关自动换行',
    'Toggle Right To Left Text': '切换左右方向',
    'Set Text Line Height': '设置行高',
    'Configure automatic Text Box resizing': '配置文本框自动缩放',

    # ── 播放 / 动画 ──
    'Play': '播放', 'Pause': '暂停', 'Stop': '停止',
    'Play TransitionIn': '播放转入',
    'Play TransitionIn/Out': '播放转入转出',
    'Play/Pause all animations': '播放暂停全部动画',
    'Storyboard Playback': '分镜播放',
    'View All Animations': '查看全部动画',
    'Disable Events': '停用事件', 'Safe Areas': '安全框',
    'Show Visible Toggle': '显示隐藏开关',
    'Fit To Window': '适应窗口', 'Resize': '调整大小',
    'Transitions': '转场', 'In/Out': '入点/出点',

    # ── 运行状态 / 提示 ──
    ' FPS': ' 帧/秒', '0 FPS': '0 帧/秒', 'Please wait...': '请稍候…',
    'Want to save changes to ': '是否保存更改：',
    'View a list of all Animations in this Document.': '查看本文档全部动画列表',
    'Crops/masks all pixels that fall outside of the object selected in this menu':
        '裁掉超出所选对象范围的所有像素',
    'Link the x, y, width and height values of this object to another object automatically.':
        '自动把位置尺寸链接到另一对象',
    'License not found, check that vMix is installed and registered correctly and try again.':
        '未找到许可证请确认vMix已激活后重试',

    # ── 撤销 / 重做动作名（显示在撤销按钮的提示里）──
    'BringForward': '上移一层', 'SendBackward': '下移一层',
    'SendToBack': '置于底层', 'BringToFront': '置于顶层',
    'CreateGroup': '创建组合', 'ChangeOrder': '调整顺序',
    'NameChange': '重命名', 'Apply Style': '应用样式',
    'AnimationCopyTo': '复制动画到',
    'SkewReset': '重置倾斜', 'CropReset': '重置裁剪', 'RadiusReset': '重置圆角',
    'Transform.Rotate': '旋转', 'Bounding.Padding': '包围留白',
    'Geometry.Type': '几何类型',
    'Ticker Direction': '滚动方向', 'Ticker Type': '滚动类型',
    'Ticker Speed': '滚动速度',
    'AnimationOptions': '动画选项', 'AnimationDirection': '动画方向',
    'SelectAnimation': '选择动画',
    'Brush Color': '画笔颜色', 'Brush Type': '画笔类型',
    'FontWeight': '字重', 'Italic': '斜体',
    'SizeMode': '尺寸模式', 'CompositingMode': '混合模式',
    # 这三个只翻 Ribbon 分组标题那一处；GetProperty("Location") 等身份用法
    # 靠落点判定自动跳过（见 IDENTITY_SINKS）。
    'Location': '位置', 'Rotate': '旋转', 'Dimensions': '尺寸',
    # 描边样式：显示与比较两侧一起翻（SELF_CONSISTENT），'Dash Dot' 早就是
    # 这样跑的，同一条代码路径，风险一致。
    'Solid': '实线', 'Dash': '虚线', 'Dot': '点线',
    'Flip': '翻转', 'Object': '对象',
    'Small': '小', 'Half': '一半', 'Full': '完整',
    # 几何画廊项（Plane/Cube，靠 Tag 选中，文本纯显示）+ 描边拐角下拉：
    # 显示中文，回读时过 ZhEn 翻回英文（见 apply_combo_zh 第 4/5 步）。
    'Cube': '立方体', 'Rounded': '圆角', 'Square': '直角',

    # ── 文件对话框筛选器 ──
    'GT Documents (*.gtxml;*.gtzip)|*.gtxml;*.gtzip|GT Zip (*.gtzip)|*.gtzip|GT XML (*.gtxml)|*.gtxml':
        'GT 文档 (*.gtxml;*.gtzip)|*.gtxml;*.gtzip|GT 压缩包 (*.gtzip)|*.gtzip|GT XML 文档 (*.gtxml)|*.gtxml',
    'Photoshop Document *.psd|*.psd': 'Photoshop 文档 *.psd|*.psd',
    'PNG Files (*.png)|*.png': 'PNG 图像 (*.png)|*.png',

    # ── 报错对话框 ──
    '\r\nSource: ': '\r\n来源：',
}


TOOL_GETTERS = ('get_toolCursor', 'get_toolText', 'get_toolRectangle',
                'get_toolEllipse', 'get_toolImage', 'get_toolText3D',
                'get_toolTicker', 'get_toolTriangle', 'get_toolRightTriangle',
                'get_toolQRCode')


def _walk_types(t):
    yield t
    for n in t.NestedTypes:
        yield from _walk_types(n)


def _all_methods(mod):
    def walk(t):
        yield t
        for n in t.NestedTypes:
            yield from walk(n)
    for t in mod.Types:
        for tt in walk(t):
            for m in tt.Methods:
                if m.HasBody:
                    yield m


def apply_tool_tag_fix(asm):
    """左侧工具条的按钮文字会被当作对象类型名送进引擎：

        frmmain.toolRectangle_Click:
            ... GraphicsEditor::set_CreateObject(this.toolEllipse.Text)

    所以按钮文字一改成中文，引擎就找不到「椭圆」这个类型，点下去直接
    NullReferenceException —— 用户遇到的 3D 艺术字报错就是这么来的。

    做法：英文类型名存进按钮的 ToolTipText（不显示在主界面），取值处从
    Text 改成 ToolTipText；中文照旧走 Text。界面全中文，引擎拿到的仍是
    Ellipse / Text3D / QRCode ...

    踩过的三个坑：
      1. 不能用 Tag —— WinForms 内部拿 Tag 存 ToolStripItemInternalLayout，
         写进去会被覆盖，取值时强制转换就抛异常。
      2. 不能在 InitializeComponent 中间插 set_Something 调用 —— 那时控件
         还没挂到 ToolStrip 上，一律炸在 Splash 阶段。
         所以要插到 ResumeLayout 之前，此时控件树已建好。
      3. 插指令前先 SimplifyMacros，写完再 OptimizeMacros，否则短跳转
         （br.s）偏移会溢出。
    """
    from Mono.Cecil.Cil import OpCodes
    from Mono.Cecil import MethodReference, ParameterDefinition
    import clr
    _cecil.load(clr)
    from Mono.Cecil.Rocks import MethodBodyRocks

    mod = asm.MainModule

    # ── 找到 frmmain.InitializeComponent 里每个工具按钮的 getter 引用 ──
    target = None
    for m in _all_methods(mod):
        if m.Name != 'InitializeComponent':
            continue
        names = [getattr(i.Operand, 'Name', '') for i in m.Body.Instructions
                 if i.OpCode == OpCodes.Callvirt and i.Operand is not None]
        if 'get_toolEllipse' in names and 'get_toolText3D' in names:
            target = m
            break
    if target is None:
        print('!! 没找到 frmmain.InitializeComponent，跳过工具按钮修复')
        return set()

    getters = {}
    text_of = {}      # getter 名 -> 按钮原本的英文字面量（就是引擎认的类型名）
    raw = list(target.Body.Instructions)
    for i, ins in enumerate(raw):
        if ins.OpCode != OpCodes.Callvirt or ins.Operand is None:
            continue
        nm = getattr(ins.Operand, 'Name', '')
        if nm in TOOL_GETTERS and nm not in getters:
            getters[nm] = ins.Operand
        if nm in TOOL_GETTERS and i + 2 < len(raw):
            nxt, nxt2 = raw[i + 1], raw[i + 2]
            if (nxt.OpCode.Value == 0x72 and isinstance(nxt.Operand, str)
                    and nxt2.OpCode == OpCodes.Callvirt
                    and getattr(nxt2.Operand, 'Name', '') == 'set_Text'):
                text_of.setdefault(nm, nxt.Operand)

    # 声明类型必须取 getter 的返回类型（ToolStripButton），不能拿 set_Text 的
    # DeclaringType —— 那是 Control，写出来会解析到 Control.set_ToolTipText，
    # 运行时报「未将对象引用设置到对象的实例」。
    tsb = getters['get_toolEllipse'].ReturnType

    set_tip = MethodReference('set_ToolTipText', mod.TypeSystem.Void, tsb)
    set_tip.HasThis = True
    set_tip.Parameters.Add(ParameterDefinition(mod.TypeSystem.String))
    get_tip = MethodReference('get_ToolTipText', mod.TypeSystem.String, tsb)
    get_tip.HasThis = True
    set_text_ref = MethodReference('set_Text', mod.TypeSystem.Void, tsb)
    set_text_ref.HasThis = True
    set_text_ref.Parameters.Add(ParameterDefinition(mod.TypeSystem.String))

    protected = set()
    body = target.Body
    MethodBodyRocks.SimplifyMacros(body)
    il = body.GetILProcessor()
    ins_all = list(body.Instructions)

    # 插入点：最后一次 ResumeLayout 之前的 ldarg.0
    anchor = None
    for i, ins in enumerate(ins_all):
        if ins.OpCode == OpCodes.Call and getattr(ins.Operand, 'Name', '') == 'ResumeLayout':
            for j in range(i - 1, max(-1, i - 4), -1):
                if ins_all[j].OpCode == OpCodes.Ldarg_0:
                    anchor = ins_all[j]
                    break
    if anchor is None:
        anchor = ins_all[-1]
        print('   （没找到 ResumeLayout，改插在方法末尾）')

    order = ['get_toolCursor', 'get_toolText', 'get_toolRectangle', 'get_toolEllipse',
             'get_toolTriangle', 'get_toolRightTriangle', 'get_toolImage',
             'get_toolText3D', 'get_toolTicker', 'get_toolQRCode']
    added = []
    for g in order:
        if g not in getters:
            continue
        if g == 'get_toolCursor':
            en, zh = '', '选择'      # 光标工具原本没有文字，类型名保持空串
        else:
            en = text_of.get(g) or g.replace('get_tool', '')
            zh = TERMS.get(en, en)
        # 顺序很重要：AutoToolTip=true 时 set_Text 会把 ToolTipText 一起改掉，
        # 所以先设中文 Text，再把英文类型名写回 ToolTipText。
        seq = [
            il.Create(OpCodes.Ldarg_0),
            il.Create(OpCodes.Callvirt, getters[g]),
            il.Create(OpCodes.Ldstr, zh),
            il.Create(OpCodes.Callvirt, set_text_ref),
            il.Create(OpCodes.Ldarg_0),
            il.Create(OpCodes.Callvirt, getters[g]),
            il.Create(OpCodes.Ldstr, en),
            il.Create(OpCodes.Callvirt, set_tip),
        ]
        protected.add(seq[6])       # 英文类型名，别被词表翻译掉
        for s in seq:
            il.InsertBefore(anchor, s)
        added.append(en)
    MethodBodyRocks.OptimizeMacros(body)

    # ── 取值处 get_Text → get_ToolTipText ──
    patched_click = 0
    for m in _all_methods(mod):
        if m.Name != 'toolRectangle_Click':
            continue
        MethodBodyRocks.SimplifyMacros(m.Body)
        for ins in list(m.Body.Instructions):
            if ins.OpCode == OpCodes.Callvirt and getattr(ins.Operand, 'Name', '') == 'get_Text':
                ins.Operand = get_tip
                patched_click += 1
        MethodBodyRocks.OptimizeMacros(m.Body)

    print('工具按钮修复：%d 个按钮写入英文 ToolTipText，%d 处取值改为 ToolTipText'
          % (len(added), patched_click))
    return protected


# ── 中文悬浮提示：英文留在 Text 上，鼠标悬停看中文 ─────────────────────
# 安全性：ToolTip 是纯显示属性。整个 exe 里没有任何一处读 RibbonItem::get_ToolTip
# 参与判断（唯一读 ToolTipText 的是左侧工具条 toolRectangle_Click，那是 WinForms
# 的 ToolStripItem，另一条路径，已由 apply_tool_tag_fix 单独处理）。
# 所以给界面项挂多少中文提示，都不会改变任何逻辑分支。
#
# 关键事实（从 C1.Win.C1Ribbon.2.dll 实测）：RibbonItem 只声明了 get_ToolTip/
# set_ToolTip，**没有 set_Text**；set_Text 是 RibbonButton / RibbonComboBox /
# RibbonGalleryItem / RibbonMenu … 各自声明的。所以不能写一个 (RibbonItem,string)
# 的助手去调 set_Text —— 运行时抛 MissingMethodException。改成每种控件一个助手，
# 内部直接复用原件里该类型自己的 set_Text 引用。
#
# 注入的方法（都挂在 UIAnimationsManager 上，纯查表/赋值，无副作用）：
#   ZhHint(string) → string            名字→中文，查不到返回 null
#   ZhTip_<控件名>(控件, string) → void  Text 照原样设；查到中文才补 ToolTip
#   ZhName(string) → string            查到中文用中文，否则原样返回
#
# 覆盖靠落点规则，不逐条硬编码：
#   1. C1 里所有 RibbonItem 子类的 set_Text 调用点 → 改调同名助手
#      （栈形状 (obj,string) 不变；RibbonGroup / RibbonTab 继承 Component，不算）
#   2. 字面量 Add("Xxx") 建出来的画廊项/菜单项 → 之后补一条中文 ToolTip
#   3. 转场画廊 Add(get_DisplayName()) → 参数先过 ZhName，Text 直接变中文
#      （已核实转场项的 Text 没有逻辑读它：SelectTransition 认的是 Tag.DisplayName）
HELPER_LOOKUP = 'ZhHint'
HELPER_NAME = 'ZhName'
HELPER_TIP_PREFIX = 'ZhTip_'
HELPER_EN = 'ZhEn'
HELPER_HOST = 'UIAnimationsManager'


def is_helper_name(n):
    return (n in (HELPER_LOOKUP, HELPER_NAME, HELPER_EN)
            or n.startswith(HELPER_TIP_PREFIX))


RIBBON_ITEM_TYPES = {
    'RibbonItem', 'RibbonDropDownBase', 'RibbonApplicationMenu', 'RibbonButton',
    'RibbonComboBox', 'RibbonControlHost', 'RibbonGallery', 'RibbonGalleryItem',
    'RibbonLabel', 'RibbonMenu', 'RibbonSplitButton', 'RibbonToggleButton',
}

# 下拉框里显示的是 GraphicsEngine 的枚举名（运行时 Enum.ToString 产生，exe 里没有
# 对应字面量可改），只能进提示表。同一英文词在不同枚举里含义不同时取最常用义。
TIP_EXTRA = {
    'None': '无',
    # GraphicsAnchor
    'TopLeft': '左上', 'TopCenter': '顶部居中', 'TopRight': '右上',
    'MiddleLeft': '左侧居中', 'MiddleCenter': '正中', 'MiddleRight': '右侧居中',
    'BottomLeft': '左下', 'BottomCenter': '底部居中', 'BottomRight': '右下',
    # GraphicsCompositingMode
    'Blend': '混合', 'Replace': '替换', 'Additive': '叠加',
    # GraphicsEventType
    'TransitionIn': '转场入点', 'TransitionOut': '转场出点',
    'DataChangeIn': '数据变化入点', 'DataChangeOut': '数据变化出点',
    'Continuous': '持续',
    'Page1': '第 1 页', 'Page2': '第 2 页', 'Page3': '第 3 页', 'Page4': '第 4 页',
    'Page5': '第 5 页', 'Page6': '第 6 页', 'Page7': '第 7 页', 'Page8': '第 8 页',
    'Page9': '第 9 页', 'Page10': '第 10 页',
    # 几何 / 拐角 / 描边样式 / 端点
    'Plane': '平面', 'Cube': '立方体', 'Triangle': '三角形',
    'Rounded': '圆角', 'Square': '直角',
    'DashDot': '点划线', 'DashDotDot': '双点划线',
    'Flat': '平头', 'Round': '圆头',
    # 字重 / 字宽 / 字形
    'Thin': '极细', 'ExtraLight': '特细', 'Light': '细', 'Book': '书体',
    'SemiLight': '半细', 'Regular': '常规', 'Medium': '中等', 'DemiBold': '半粗',
    'Bold': '粗体', 'ExtraBold': '特粗', 'Black': '黑体', 'ExtraBlack': '极黑',
    'UltraCondensed': '超窄', 'ExtraCondensed': '特窄', 'Condensed': '窄',
    'SemiCondensed': '半窄', 'SemiExpanded': '半宽', 'Expanded': '宽',
    'ExtraExpanded': '特宽', 'UltraExpanded': '超宽', 'Undefined': '未定义',
    'Oblique': '斜体', 'Italic': '意大利体',
    # 对齐 / 自动尺寸 / 质量 / Alpha / 透视
    'Justified': '两端对齐', 'Fixed': '固定', 'Shrink': '缩小适应',
    'WidthAndHeight': '宽高自适应', 'Low': '低', 'High': '高',
    'Premultiplied': '预乘', 'Straight': '直通', 'Offset': '偏移',
    'Centered': '居中', 'Normal': '正常',
    # 笔刷 / 渐变 / 平铺 / 尺寸模式
    'LinearGradient': '线性渐变', 'RadialGradient': '径向渐变', 'Bitmap': '位图',
    'Linear': '线性', 'Radial': '径向', 'Clamp': '钳制', 'Wrap': '平铺',
    'Mirror': '镜像', 'Stretch': '拉伸', 'Original': '原始',
    # 位图位置 / 插值 / 动画动作
    'Looped': '循环', 'Stretched': '拉伸填充', 'Once': '一次',
    'CubicEasingInOut': '三次缓入缓出', 'CubicEasingIn': '三次缓入',
    'CubicEasingOut': '三次缓出', 'BounceIn': '弹入', 'BounceOut': '弹出',
    'Hold': '保持',
    # 遮罩 / 换行 / 阅读方向 / 轴 / 文本效果
    'NoWrap': '不换行', 'LeftToRight': '从左到右', 'RightToLeft': '从右到左',
    'Both': '双向', 'SingleLine': '单行', 'Uppercase': '全大写',
    # 效果类型
    'GaussianBlur': '高斯模糊', 'Skew': '斜切', 'FlipX': '水平翻转',
    'FlipY': '垂直翻转', 'Reflection': '倒影', 'Composite': '合成',
    # 转场名（FillAnimations 里由 DisplayName 运行时给出）
    'Fade': '淡入淡出', 'Fly': '飞入', 'Bounce': '弹跳', 'ZoomFade': '缩放淡入',
    'Zoom': '缩放', 'Scroll': '滚动', 'Rotate': '旋转',
    'RotateContinuous': '持续旋转', 'Reveal': '揭示', 'Expand': '展开',
    'FillOffset': '填充偏移', 'StrokeOffset': '描边偏移',
    'ImageSequence': '图片序列', 'ImageSequenceLoop': '图片序列循环',
    'BlinkContinuous': '持续闪烁', 'Hidden': '隐藏',
}

# 构造函数里拿到控件、但从不 set_Text 的那些下拉/画廊/菜单：
# 在 .ctor 里 set_m_X(...) 之后补一条静态中文提示（键 = 字段名）。
CTOR_TIPS = {
    'UIFormatManager': {
        '_m_Geometry': '几何形状：平面 / 立方体 / 圆角 / 直角',
        '_m_BoundingSource': '包围来源：用哪个对象的边框做包围',
        '_m_Anchor': '锚点：旋转与缩放的中心位置',
        '_m_CompositingMode': '混合模式',
        '_m_ImageSize': '图像尺寸模式',
        '_m_TickerType': '滚动字幕类型',
        '_m_TickerDirection': '滚动字幕方向',
    },
    'UIAnimationsManager': {
        '_m_EventType': '分镜事件：切到哪个分镜 / 页面',
        '_m_Style': '转场样式（缓动曲线）',
        '_m_Axis': '动画轴向',
    },
    'UIBrushManager': {
        '_m_StrokeStyle': '线型',
        '_m_CornerStyle': '拐角样式',
    },
    # 蒙版菜单的项是对象名（数据），翻不了，只能给控件本身挂提示
    'UIEffectsManager': {
        '_m_Mask': '蒙版：选择用哪个对象做蒙版',
    },
}


def _tip_dict():
    """提示表 = 词表 + 枚举名。词表里的词多半已经翻成中文，查不到就自然没有提示。"""
    d = dict(TERMS)
    d.update(TIP_EXTRA)
    return d


def _c1_set_text_sites(mod):
    """{控件类型名: (set_Text 引用, [调用点指令])} —— 只认 C1 RibbonItem 子类。"""
    import clr
    _cecil.load(clr)
    from Mono.Cecil.Cil import OpCodes
    out = {}
    for m in _all_methods(mod):
        if is_helper_name(m.Name):
            continue
        for ins in m.Body.Instructions:
            if ins.OpCode not in (OpCodes.Call, OpCodes.Callvirt):
                continue
            o = ins.Operand
            if getattr(o, 'Name', '') != 'set_Text':
                continue
            dt = getattr(o, 'DeclaringType', None)
            if dt is None or dt.Name not in RIBBON_ITEM_TYPES:
                continue
            if 'C1Ribbon' not in str(getattr(dt.Scope, 'Name', '')):
                continue
            ref, hits = out.setdefault(dt.Name, (o, []))
            hits.append(ins)
    return out


def apply_hints(asm):
    """给保留英文的界面项补中文悬浮提示。返回 (set_Text 处, Add 处, 转场处, 助手数)。"""
    import clr
    _cecil.load(clr)
    from Mono.Cecil import (MethodAttributes, MethodDefinition, MethodReference,
                            ParameterDefinition)
    from Mono.Cecil.Cil import OpCodes, Instruction, VariableDefinition
    from Mono.Cecil.Rocks import MethodBodyRocks

    mod = asm.MainModule
    void, strT, boolT = mod.TypeSystem.Void, mod.TypeSystem.String, mod.TypeSystem.Boolean

    host = None
    for t in mod.Types:
        for tt in _walk_types(t):
            if tt.Name == HELPER_HOST:
                host = tt
    if host is None:
        print('!! 找不到 %s，跳过悬浮提示' % HELPER_HOST)
        return 0, 0, 0, 0

    # RibbonItem::set_ToolTip 的引用直接复用原件里现成的那条
    set_tip = None
    for m in _all_methods(mod):
        for ins in m.Body.Instructions:
            o = ins.Operand
            if (getattr(o, 'Name', '') == 'set_ToolTip'
                    and getattr(getattr(o, 'DeclaringType', None), 'Name', '') == 'RibbonItem'):
                set_tip = o
                break
        if set_tip is not None:
            break
    if set_tip is None:
        print('!! 找不到 RibbonItem::set_ToolTip，跳过悬浮提示')
        return 0, 0, 0, 0

    def new_helper(name, ret, params):
        # ParameterAttributes.None 在 Python 里写不出来（关键字），不传就是 None
        h = MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static
                             | MethodAttributes.HideBySig, ret)
        for pn, pt in params:
            p = ParameterDefinition(pt)
            p.Name = pn
            h.Parameters.Add(p)
        host.Methods.Add(h)
        return h

    eq = MethodReference('op_Equality', boolT, strT)
    eq.HasThis = False
    eq.Parameters.Add(ParameterDefinition(strT))
    eq.Parameters.Add(ParameterDefinition(strT))

    tip = _tip_dict()

    # ZhHint：顺序比较，命中就返回中文，末尾返回 null
    hint = new_helper(HELPER_LOOKUP, strT, [('s', strT)])
    ilp = hint.Body.GetILProcessor()
    labels = [(Instruction.Create(OpCodes.Ldstr, zh), Instruction.Create(OpCodes.Ret))
              for zh in tip.values()]
    for en, (lab, _) in zip(tip.keys(), labels):
        ilp.Append(Instruction.Create(OpCodes.Ldarg_0))
        ilp.Append(Instruction.Create(OpCodes.Ldstr, en))
        ilp.Append(Instruction.Create(OpCodes.Call, eq))
        ilp.Append(Instruction.Create(OpCodes.Brtrue, lab))
    ilp.Append(Instruction.Create(OpCodes.Ldnull))
    ilp.Append(Instruction.Create(OpCodes.Ret))
    for lab, ret in labels:
        ilp.Append(lab)
        ilp.Append(ret)

    # ZhName：有中文就用中文，没有就原样返回
    zname = new_helper(HELPER_NAME, strT, [('s', strT)])
    ilp = zname.Body.GetILProcessor()
    tail = Instruction.Create(OpCodes.Ret)
    for ins in (Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Call, hint),
                Instruction.Create(OpCodes.Dup),
                Instruction.Create(OpCodes.Brtrue, tail),
                Instruction.Create(OpCodes.Pop),
                Instruction.Create(OpCodes.Ldarg_0),
                tail):
        ilp.Append(ins)

    # ── 1. 每种控件一个 ZhTip_<类型>：Text 照原样，顺带把中文挂到 ToolTip ──
    sites = _c1_set_text_sites(mod)
    n_text = 0
    for tname in sorted(sites):
        set_text, hits = sites[tname]
        item_t = set_text.DeclaringType
        h = new_helper(HELPER_TIP_PREFIX + tname, void, [('item', item_t), ('s', strT)])
        h.Body.InitLocals = True
        h.Body.Variables.Add(VariableDefinition(strT))
        ilp = h.Body.GetILProcessor()
        done = Instruction.Create(OpCodes.Ret)
        for ins in (Instruction.Create(OpCodes.Ldarg_0),
                    Instruction.Create(OpCodes.Ldarg_1),
                    Instruction.Create(OpCodes.Callvirt, set_text),
                    Instruction.Create(OpCodes.Ldarg_1),
                    Instruction.Create(OpCodes.Call, hint),
                    Instruction.Create(OpCodes.Stloc_0),
                    Instruction.Create(OpCodes.Ldloc_0),
                    Instruction.Create(OpCodes.Brfalse, done),
                    Instruction.Create(OpCodes.Ldarg_0),
                    Instruction.Create(OpCodes.Ldloc_0),
                    Instruction.Create(OpCodes.Callvirt, set_tip),
                    done):
            ilp.Append(ins)
        for ins in hits:
            ins.OpCode = OpCodes.Call
            ins.Operand = h
            n_text += 1

    # ── 2. 字面量 Add("Xxx") 之后补一条中文提示 ──
    n_add = 0
    for m in _all_methods(mod):
        if is_helper_name(m.Name):
            continue
        raw = list(m.Body.Instructions)
        hits = []
        for i, ins in enumerate(raw):
            if ins.OpCode.Value != 0x72 or not isinstance(ins.Operand, str):
                continue
            if ins.Operand not in tip or i + 1 >= len(raw):
                continue
            add = raw[i + 1]
            if add.OpCode not in (OpCodes.Call, OpCodes.Callvirt) or add.Operand is None:
                continue
            if getattr(add.Operand, 'Name', '') != 'Add':
                continue
            rt = str(getattr(add.Operand, 'ReturnType', ''))
            if not (rt.endswith('RibbonItem') or rt.endswith('RibbonGalleryItem')):
                continue   # 只认画廊/按钮项，别误伤别的 Add(string)
            hits.append((i, ins.Operand))
        if not hits:
            continue
        body = m.Body
        MethodBodyRocks.SimplifyMacros(body)   # 宏 → 长格式，指令数不变
        ins_all = list(body.Instructions)
        ip = body.GetILProcessor()
        for i, s in reversed(hits):
            add = ins_all[i + 1]
            ip.InsertAfter(add, Instruction.Create(OpCodes.Callvirt, set_tip))
            ip.InsertAfter(add, Instruction.Create(OpCodes.Call, hint))
            ip.InsertAfter(add, Instruction.Create(OpCodes.Ldstr, s))
            ip.InsertAfter(add, Instruction.Create(OpCodes.Dup))
            n_add += 1
        MethodBodyRocks.OptimizeMacros(body)

    # ── 3. 转场画廊：Add(ZhName(DisplayName))，画廊里直接显示中文 ──
    n_anim = 0
    for m in _all_methods(mod):
        if m.Name != 'FillAnimations':
            continue
        raw = list(m.Body.Instructions)
        sites_a = [i for i, ins in enumerate(raw)
                   if ins.OpCode in (OpCodes.Call, OpCodes.Callvirt) and ins.Operand is not None
                   and getattr(ins.Operand, 'Name', '') == 'Add'
                   and 'RibbonGalleryItemCollection' in str(getattr(ins.Operand, 'DeclaringType', ''))
                   and i >= 1 and getattr(raw[i - 1].Operand, 'Name', '') == 'get_DisplayName']
        if not sites_a:
            continue
        body = m.Body
        MethodBodyRocks.SimplifyMacros(body)
        ins_all = list(body.Instructions)
        ip = body.GetILProcessor()
        for i in reversed(sites_a):
            ip.InsertAfter(ins_all[i - 1], Instruction.Create(OpCodes.Call, zname))
            n_anim += 1
        MethodBodyRocks.OptimizeMacros(body)

    # ── 4. 构造函数里补静态提示：这些控件从来没有 set_Text，ZhTip 挂不上 ──
    n_ctor = 0
    for t in mod.Types:
        for tt in _walk_types(t):
            tbl = CTOR_TIPS.get(tt.Name)
            if not tbl:
                continue
            fields = {f.Name: f for f in tt.Fields}
            # 手拼的 getter 引用必须真的有对应属性，否则一点就 MissingMethodException
            props = set(p.Name for p in tt.Properties if p.GetMethod)
            for m in tt.Methods:
                if m.Name != '.ctor' or not m.HasBody:
                    continue
                raw = list(m.Body.Instructions)
                hits = []
                for i, ins in enumerate(raw):
                    if ins.OpCode not in (OpCodes.Call, OpCodes.Callvirt) or ins.Operand is None:
                        continue
                    nm = getattr(ins.Operand, 'Name', '')
                    if not nm.startswith('set_'):
                        continue
                    fname = '_' + nm[4:]
                    if fname in tbl and fname in fields and fname[1:] in props:
                        hits.append((i, fname))
                if not hits:
                    continue
                body = m.Body
                MethodBodyRocks.SimplifyMacros(body)
                ins_all = list(body.Instructions)
                ip = body.GetILProcessor()
                for i, fname in reversed(hits):
                    f = fields[fname]
                    getter = MethodReference('get_' + fname[1:], f.FieldType, tt)
                    getter.HasThis = True
                    call = ins_all[i]
                    ip.InsertAfter(call, Instruction.Create(OpCodes.Callvirt, set_tip))
                    ip.InsertAfter(call, Instruction.Create(OpCodes.Ldstr, tbl[fname]))
                    ip.InsertAfter(call, Instruction.Create(OpCodes.Callvirt, getter))
                    ip.InsertAfter(call, Instruction.Create(OpCodes.Ldarg_0))
                    n_ctor += 1
                MethodBodyRocks.OptimizeMacros(body)

    print('静态提示：%d 个从不 set_Text 的下拉/画廊补了中文提示' % n_ctor)
    return n_text, n_add, n_anim, len(sites)


TIP_TIMING = ((60, 'InitialDelay'), (30, 'ReshowDelay'), (15000, 'AutoPopDelay'))
# 布尔开关：vMix 插件那套是 ShowAlways=true / UseFading=false，顺带把提示总开关打开
TIP_FLAGS = ((True, 'Active'), (True, 'ShowAlways'), (False, 'UseFading'))


def apply_tip_timing(asm):
    r"""C1 的悬停提示按 vMix 插件那套节奏来：60ms 弹出 / 30ms 重显 / 15s 自动收起。

    参考 vmix-l10n\plugin\ZhUiDataSource.cs:2622 EnsureTip()。
    只改 C1Ribbon.ToolTipSettings 的三个延迟值，不碰任何控件、不改事件处理。
    """
    import clr
    from System import Int32
    from Mono.Cecil import (MethodReference, ParameterDefinition, TypeReference)
    from Mono.Cecil.Cil import OpCodes, Instruction

    mod = asm.MainModule
    form = None
    for t in mod.Types:
        for tt in _walk_types(t):
            if tt.Name == 'frmmain':
                form = tt
    if form is None:
        print('!! 找不到 frmmain，跳过提示节奏设置')
        return 0
    ribbon_f = None
    for f in form.Fields:
        if f.FieldType.Name == 'C1Ribbon':
            ribbon_f = f
            break
    if ribbon_f is None:
        print('!! 找不到 C1Ribbon 字段，跳过提示节奏设置')
        return 0
    ribbon_t = mod.ImportReference(ribbon_f.FieldType)
    # 不去 Resolve 外部程序集（Cecil 默认解析器找不到 C1 的依赖），直接按名字造引用
    settings_t = TypeReference('C1.Win.C1Ribbon', 'ToolTipSettings', mod, ribbon_t.Scope)
    void = mod.TypeSystem.Void
    int32 = mod.TypeSystem.Int32

    get_menu = MethodReference('get_' + ribbon_f.Name[1:], ribbon_t, form)
    get_menu.HasThis = True
    get_settings = MethodReference('get_ToolTipSettings', settings_t, ribbon_t)
    get_settings.HasThis = True

    def setter(name):
        r = MethodReference(name, void, settings_t)
        r.HasThis = True
        r.Parameters.Add(ParameterDefinition(int32))
        return r

    def flag_setter(name):
        r = MethodReference(name, void, settings_t)
        r.HasThis = True
        r.Parameters.Add(ParameterDefinition(mod.TypeSystem.Boolean))
        return r

    target = None
    for m in form.Methods:
        if m.Name == 'InitializeComponent' and m.HasBody:
            target = m
    if target is None:
        print('!! 找不到 frmmain::InitializeComponent，跳过提示节奏设置')
        return 0
    body = target.Body
    ip = body.GetILProcessor()
    last = list(body.Instructions)[-1]
    seq = [Instruction.Create(OpCodes.Ldarg_0),
           Instruction.Create(OpCodes.Callvirt, get_menu),
           Instruction.Create(OpCodes.Callvirt, get_settings)]
    for value, name in TIP_TIMING:
        seq.append(Instruction.Create(OpCodes.Dup))
        # 必须显式 Int32：裸 Python int 会命中 Create(OpCode, Int64) 重载，而它只收 ldc.i8
        seq.append(Instruction.Create(OpCodes.Ldc_I4, Int32(value)))
        seq.append(Instruction.Create(OpCodes.Callvirt, setter('set_' + name)))
    for value, name in TIP_FLAGS:
        seq.append(Instruction.Create(OpCodes.Dup))
        seq.append(Instruction.Create(OpCodes.Ldc_I4, Int32(1 if value else 0)))
        seq.append(Instruction.Create(OpCodes.Callvirt, flag_setter('set_' + name)))
    seq.append(Instruction.Create(OpCodes.Pop))
    for ins in seq:
        ip.InsertBefore(last, ins)
    print('提示节奏：弹出 %dms / 重显 %dms / 自动收起 %dms（对齐 vMix 插件）'
          % (TIP_TIMING[0][0], TIP_TIMING[1][0], TIP_TIMING[2][0]))
    return 1


# 字体组只有这三个是 RibbonToggleButton（粗体走字重下拉，不在这里）
FONT_TIPS = {
    'cmdItalic': '斜体', 'cmdUnderline': '下划线', 'cmdStrikethrough': '删除线',
}


def _find_type(mod, name):
    for t in mod.Types:
        for tt in _walk_types(t):
            if tt.Name == name:
                return tt
    return None


def _helper_method(mod, name):
    """UIAnimationsManager 上已造好的助手方法。"""
    host = _find_type(mod, HELPER_HOST)
    if host is None:
        return None
    for m in host.Methods:
        if m.Name == name:
            return m
    return None


def _static_ref(method):
    """方法定义 → 静态调用引用（参数照抄，HasThis=False）。"""
    from Mono.Cecil import MethodReference
    from Mono.Cecil import ParameterDefinition
    r = MethodReference(method.Name, method.ReturnType, method.DeclaringType)
    r.HasThis = False
    for p in method.Parameters:
        r.Parameters.Add(ParameterDefinition(p.ParameterType))
    return r


def make_zen(asm):
    """造 ZhEn：中文 → 英文。枚举框显示中文、逻辑回读时用它翻回去。"""
    import clr
    _cecil.load(clr)
    from Mono.Cecil import (MethodAttributes, MethodDefinition, MethodReference,
                            ParameterDefinition)
    from Mono.Cecil.Cil import OpCodes, Instruction

    mod = asm.MainModule
    host = _find_type(mod, HELPER_HOST)
    if host is None:
        print('!! 找不到 %s，跳过 ZhEn' % HELPER_HOST)
        return None
    strT, boolT = mod.TypeSystem.String, mod.TypeSystem.Boolean

    h = MethodDefinition(HELPER_EN, MethodAttributes.Public | MethodAttributes.Static
                         | MethodAttributes.HideBySig, strT)
    p = ParameterDefinition(strT)
    p.Name = 's'
    h.Parameters.Add(p)
    host.Methods.Add(h)

    eq = MethodReference('op_Equality', boolT, strT)
    eq.HasThis = False
    eq.Parameters.Add(ParameterDefinition(strT))
    eq.Parameters.Add(ParameterDefinition(strT))

    # 反向表；一个中文对上多个英文时整条丢掉（枚举名不能有歧义）
    rev, clash = {}, set()
    for en, zh in _tip_dict().items():
        if zh == en:
            continue
        if zh in rev:
            clash.add(zh)
            continue
        rev[zh] = en
    for zh in clash:
        rev.pop(zh, None)

    ilp = h.Body.GetILProcessor()
    # 每个键：命中就跳到末尾的 'ldstr en; ret'，不命中继续比对下一组。
    # 旧写法把 brtrue 的目标放在紧随其后的位置，等于「等不等都往下走」→ 恒返回第一条英文。
    labels = [(Instruction.Create(OpCodes.Ldstr, en), Instruction.Create(OpCodes.Ret))
              for en in rev.values()]
    for zh, (lab, _) in zip(rev.keys(), labels):
        ilp.Append(Instruction.Create(OpCodes.Ldarg_0))
        ilp.Append(Instruction.Create(OpCodes.Ldstr, zh))
        ilp.Append(Instruction.Create(OpCodes.Call, eq))
        ilp.Append(Instruction.Create(OpCodes.Brtrue, lab))
    ilp.Append(Instruction.Create(OpCodes.Ldarg_0))
    ilp.Append(Instruction.Create(OpCodes.Ret))
    for lab, ret in labels:
        ilp.Append(lab)
        ilp.Append(ret)
    print('ZhEn：%d 条中文→英文（歧义丢掉 %d 条）' % (len(rev), len(clash)))
    return h


def apply_combo_zh(asm):
    """枚举下拉框：项显示中文，回读时翻回英文；阴影/倒影画廊的 None 显示「无」。

    枚举框的项是运行时 Enum.ToString() 造的（UIHelper::FillComboFromEnum），
    exe 里没有字面量，词表替换碰不到 → 只能在生成项的那一刻过一道 ZhName。
    回读走 UIHelper::GetEnumFromCombo / RibbonComboWrapper::get_Value，那两处过 ZhEn。
    """
    import clr
    _cecil.load(clr)
    from Mono.Cecil.Cil import OpCodes, Instruction

    mod = asm.MainModule
    zh_name, zh_en = _helper_method(mod, HELPER_NAME), _helper_method(mod, HELPER_EN)
    if zh_name is None or zh_en is None:
        print('!! 缺 ZhName/ZhEn，跳过下拉框中文化')
        return 0, 0, 0
    name_ref, en_ref = _static_ref(zh_name), _static_ref(zh_en)

    n_show = n_back = n_gallery = 0
    for t in mod.Types:
        for tt in _walk_types(t):
            for m in tt.Methods:
                if not m.HasBody or is_helper_name(m.Name):
                    continue
                ins = list(m.Body.Instructions)
                combo_kinds = [p.ParameterType.Name for p in m.Parameters
                               if p.ParameterType.Name in ('RibbonComboBox', 'ComboBox')]
                ip = [None]

                def after(target, call):
                    if ip[0] is None:
                        ip[0] = m.Body.GetILProcessor()
                    ip[0].InsertAfter(target, Instruction.Create(OpCodes.Call, call))

                # 1. 枚举 → 下拉项文字：显示中文
                if tt.Name == 'UIHelper' and m.Name == 'FillComboFromEnum' and combo_kinds:
                    for x in ins:
                        o = x.Operand
                        if (x.OpCode == OpCodes.Callvirt
                                and getattr(o, 'Name', '') == 'ToString'
                                and getattr(getattr(o, 'DeclaringType', None), 'Name', '') == 'Object'):
                            after(x, name_ref)
                            n_show += 1
                            break

                # 2. 下拉项文字 → 枚举：读之前翻回英文
                if ((tt.Name == 'UIHelper' and m.Name == 'GetEnumFromCombo' and combo_kinds)
                        or (tt.Name == 'RibbonComboWrapper' and m.Name == 'get_Value')):
                    for x in ins:
                        o = x.Operand
                        if (x.OpCode == OpCodes.Callvirt
                                and getattr(o, 'Name', '') == 'get_Text'
                                and getattr(getattr(o, 'DeclaringType', None), 'Name', '')
                                in ('RibbonComboBox', 'ComboBox')):
                            after(x, en_ref)
                            n_back += 1
                            break

                # 4. 几何画廊标题：运行时由 Geometry.Type.ToString() 造，词表碰不到
                if tt.Name == 'UIFormatManager' and m.Name == 'UpdateUI':
                    for i, x in enumerate(ins):
                        o = x.Operand
                        if (x.OpCode == OpCodes.Callvirt
                                and getattr(o, 'Name', '') == 'ToString'
                                and getattr(getattr(o, 'DeclaringType', None), 'Name', '') == 'Enum'
                                and i + 1 < len(ins)
                                and getattr(ins[i + 1].Operand, 'Name', '') == 'ZhTip_RibbonGallery'):
                            after(x, name_ref)
                            n_show += 1
                            break

                # 5. 描边拐角下拉：项显示中文；TextChanged 里与 Rounded/Square 比较，读前翻回英文
                if tt.Name == 'UIBrushManager' and m.Name == 'm_CornerStyle_TextChanged':
                    for x in ins:
                        o = x.Operand
                        if (x.OpCode == OpCodes.Callvirt
                                and getattr(o, 'Name', '') == 'get_Text'
                                and getattr(getattr(o, 'DeclaringType', None), 'Name', '') == 'RibbonComboBox'):
                            after(x, en_ref)
                            n_back += 1
                            break

                # 3. 阴影/倒影画廊项：None 等显示中文（是否加效果看 Tag，不看 Text）
                if tt.Name == 'UIEffectsManager' and m.Name == 'AddEffectOption':
                    for i, x in enumerate(ins):
                        if (x.OpCode == OpCodes.Ldarg_2 and i + 1 < len(ins)
                                and getattr(ins[i + 1].Operand, 'Name', '') == 'Add'):
                            after(x, name_ref)
                            n_gallery += 1
                            break

    print('下拉框：%d 个枚举框显示中文、回读翻回英文 %d 处、%d 个画廊项显示中文'
          % (n_show, n_back, n_gallery))
    return n_show, n_back, n_gallery


def apply_font_tips(asm):
    """主页字体组的 粗体/斜体/下划线/删除线 是 RibbonToggleButton，Text 恒为空，
    没有 set_Text 站点 → ZhTip 覆盖不到，只能在 InitializeComponent 里补静态提示。"""
    import clr
    _cecil.load(clr)
    from Mono.Cecil import MethodReference
    from Mono.Cecil.Cil import OpCodes, Instruction

    mod = asm.MainModule
    form = _find_type(mod, 'frmmain')
    if form is None:
        print('!! 找不到 frmmain，跳过字体按钮提示')
        return 0
    set_tip = None
    for m in _all_methods(mod):
        for ins in m.Body.Instructions:
            o = ins.Operand
            if (getattr(o, 'Name', '') == 'set_ToolTip'
                    and getattr(getattr(o, 'DeclaringType', None), 'Name', '') == 'RibbonItem'):
                set_tip = o
                break
        if set_tip is not None:
            break
    if set_tip is None:
        print('!! 找不到 RibbonItem::set_ToolTip，跳过字体按钮提示')
        return 0

    fields = {f.Name: f for f in form.Fields}
    n = 0
    for m in form.Methods:
        if m.Name != 'InitializeComponent' or not m.HasBody:
            continue
        raw = list(m.Body.Instructions)
        hits = []
        for i, x in enumerate(raw):
            if x.OpCode != OpCodes.Ldstr or not isinstance(x.Operand, str):
                continue
            fname = x.Operand
            if fname not in FONT_TIPS or ('_' + fname) not in fields or i + 1 >= len(raw):
                continue
            if getattr(raw[i + 1].Operand, 'Name', '') != 'set_Name':
                continue
            hits.append((raw[i + 1], fname))
        if not hits:
            continue
        ip = m.Body.GetILProcessor()
        for call, fname in reversed(hits):
            f = fields['_' + fname]
            getter = MethodReference('get_' + fname, mod.ImportReference(f.FieldType), form)
            getter.HasThis = True
            ip.InsertAfter(call, Instruction.Create(OpCodes.Callvirt, set_tip))
            ip.InsertAfter(call, Instruction.Create(OpCodes.Ldstr, FONT_TIPS[fname]))
            ip.InsertAfter(call, Instruction.Create(OpCodes.Callvirt, getter))
            ip.InsertAfter(call, Instruction.Create(OpCodes.Ldarg_0))
            n += 1
    print('字体按钮提示：%d 个（%s）' % (n, '、'.join(FONT_TIPS.values())))
    return n


NONE_ZH = '无'


def none_site_ok(m, body, i, sk):
    """'None' 只在这几种确定安全的落点上翻，其余（转场/特效比较、SelectTransition 参数）保持英文。

    ① 蒙版/包围菜单：项文字与点击时的 CompareString 一起翻，恒等不变；
    ② ClearObjectMenu 补进去的首项；③ RibbonMenu/RibbonGallery 的纯显示标题。
    """
    if m.Name in ('MaskItemClick', 'BoundingItemClick'):
        return True
    if m.Name == 'ClearObjectMenu' and sk == 'RibbonItemCollection::Add':
        return True
    return sk in ('RibbonMenu::set_Text', 'RibbonGallery::set_Text')


TITLE_ZH = 'GT 字幕设计器 汉化版 - 6.0.0.3'


def apply_title(asm):
    r"""窗口标题改名：只把 UpdateTitle 里的 UIHelper::get_Title() 换成中文常量。

    原标题来自 GraphicsEngine.GraphicsLicensing::get_Title()（引擎侧），
    改引擎会牵动 vMix 运行时，所以只在设计器这一侧覆盖显示。
    """
    from Mono.Cecil.Cil import OpCodes
    n = 0
    for m in _all_methods(asm.MainModule):
        if str(m.Name) != 'UpdateTitle' or not m.HasBody:
            continue
        for ins in m.Body.Instructions:
            op = ins.Operand
            if ins.OpCode not in (OpCodes.Call, OpCodes.Callvirt) or op is None:
                continue
            if (getattr(op, 'Name', '') == 'get_Title'
                    and 'UIHelper' in str(getattr(getattr(op, 'DeclaringType', None), 'FullName', ''))):
                ins.OpCode = OpCodes.Ldstr
                ins.Operand = TITLE_ZH
                n += 1
    print('窗口标题：%d 处改为 %r' % (n, TITLE_ZH))
    return n


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--dry-run', action='store_true')
    ap.add_argument('--restore', action='store_true', help='用 .orig 覆盖回来')
    ap.add_argument('--no-tag', action='store_true',
                    help='不修工具按钮的对象类型名（会重现 3D 文本报错）')
    ap.add_argument('--no-font', action='store_true',
                    help='保留原来的 Segoe UI 字体（中文会回落到宋体，偏糊）')
    ap.add_argument('--no-hint', action='store_true',
                    help='不给保留英文的项加中文悬浮提示')
    a = ap.parse_args()

    if a.restore:
        import shutil
        if not os.path.exists(SRC):
            print('没有备份：', SRC)
            return 1
        shutil.copy2(SRC, DST)
        print('已还原 →', DST)
        return 0

    if not os.path.exists(SRC):
        print('缺少原始文件：', SRC)
        return 1

    import clr
    _cecil.load(clr)
    from Mono.Cecil import AssemblyDefinition

    asm = AssemblyDefinition.ReadAssembly(SRC)

    protected = set()
    if not a.no_tag:
        protected = apply_tool_tag_fix(asm)

    def walk(t):
        yield t
        for n in t.NestedTypes:
            yield from walk(n)

    from Mono.Cecil.Cil import OpCodes

    def methods():
        for t in asm.MainModule.Types:
            for tt in walk(t):
                for m in tt.Methods:
                    # ZhHint/ZhTip_*/ZhName 里的英文名是查表键，不能翻
                    if m.HasBody and not is_helper_name(m.Name):
                        yield m

    def sink_of(body, i):
        """ldstr 后面紧跟的那个调用 —— 这句话最终落到哪儿。"""
        if i + 1 >= len(body):
            return None
        nxt = body[i + 1]
        if (nxt.OpCode in (OpCodes.Call, OpCodes.Callvirt, OpCodes.Newobj)
                and nxt.Operand is not None):
            dt = getattr(nxt.Operand, 'DeclaringType', None)
            name = getattr(nxt.Operand, 'Name', '')
            return '%s::%s' % (str(dt).split('.')[-1], name) if dt is not None else name
        return None

    def undo_prop_offsets(body):
        """AddUndo(desc, obj, prop) 的第三个参数是**属性路径**（GetProperty 用），不是文字。

        AddUndo(string, GraphicsObject, string) 内部走 GraphicsProperties::GetProperty(prop)，
        查不到就抛 "Invalid Property: xxx"。所以紧挨着这个重载调用之前的最后一条 ldstr
        一律当身份串，绝不翻译 —— 这是 v6 "Invalid Property: 几何类型" 崩溃的根因。
        """
        out = set()
        for j, ins in enumerate(body):
            if ins.OpCode not in (OpCodes.Call, OpCodes.Callvirt) or ins.Operand is None:
                continue
            full = str(getattr(ins.Operand, 'FullName', '') or '')
            if 'AddUndo' in full and 'GraphicsObject,System.String' in full:
                for k in range(j - 1, -1, -1):
                    if body[k].OpCode.Value == 0x72 and isinstance(body[k].Operand, str):
                        out.add(body[k].Offset)
                        break
        return out

    def looks_like_lookup(body, i):
        """往后几条内就是比较/查表调用 —— 这句是拿来找东西的，不是给人看的。"""
        for j in range(i + 1, min(len(body), i + 4)):
            ins = body[j]
            if ins.OpCode in (OpCodes.Call, OpCodes.Callvirt) and ins.Operand is not None:
                return getattr(ins.Operand, 'Name', '') in COMPARE_METHODS
        return False

    # ── 第一遍：哪些字符串有"身份"用途（查表键 / 比较对象 / 控件名）──
    used_as_key = set()
    for m in methods():
        body = list(m.Body.Instructions)
        props = undo_prop_offsets(body)
        for i, ins in enumerate(body):
            if ins.OpCode.Value != 0x72 or not isinstance(ins.Operand, str):
                continue
            if ins in protected:
                continue
            if (ins.Offset in props or sink_of(body, i) in IDENTITY_SINKS
                    or looks_like_lookup(body, i)):
                used_as_key.add(ins.Operand)

    # ── 第二遍：按落点决定翻不翻 ──
    hits, skipped = {}, {}
    n_font = 0
    font_from = () if a.no_font else FONTS
    for m in methods():
        body = list(m.Body.Instructions)
        props = undo_prop_offsets(body)
        for i, ins in enumerate(body):
            if ins.OpCode.Value != 0x72 or not isinstance(ins.Operand, str):
                continue
            s = ins.Operand
            if ins in protected:
                continue
            if font_from and s in font_from:
                n_font += 1
                if not a.dry_run:
                    ins.Operand = FONT_TO
                continue
            if s == 'None':
                sk0 = sink_of(body, i)
                if none_site_ok(m, body, i, sk0):
                    hits[s] = hits.get(s, 0) + 1
                    if not a.dry_run:
                        ins.Operand = NONE_ZH
                else:
                    skipped.setdefault(s, sk0 or '无落点')
                continue
            if s not in TERMS:
                continue
            sk = sink_of(body, i)
            if s in SELF_CONSISTENT:
                ok = True             # 显示和比较两侧一起翻，行为不变
            elif s in FORCE_TERMS and not (sk in IDENTITY_SINKS or looks_like_lookup(body, i)):
                ok = True             # 查表那侧仍是英文（上面两条已排除），这里只翻标签
            elif ins.Offset in props:
                ok = False             # AddUndo 的属性路径，改了 GetProperty 就查不到
                skipped.setdefault(s, 'AddUndo 属性路径')
            elif sk in IDENTITY_SINKS or looks_like_lookup(body, i):
                ok = False
                skipped.setdefault(s, sk or '比较/查表')
            elif sk in DISPLAY_SINKS:
                ok = True             # 明确是给人看的落点，优先于 NEVER
            elif s in NEVER or s in used_as_key:
                ok = False            # 没有明确落点、别处又当键用 → 保守不动
                skipped.setdefault(s, sk or '无落点')
            else:
                ok = True             # 字段赋值 / 拼接参数这类无落点的显示串
            if not ok:
                continue
            hits[s] = hits.get(s, 0) + 1
            if not a.dry_run:
                ins.Operand = TERMS[s]

    # 悬浮提示放在词表替换之后：此时保留下来的英文才是"必须留英文"的，提示才不会白挂
    n_hint_text = n_hint_add = n_hint_anim = n_hint_fn = 0
    n_combo = (0, 0, 0)
    n_font_tip = 0
    if not a.no_hint and not a.dry_run:
        n_hint_text, n_hint_add, n_hint_anim, n_hint_fn = apply_hints(asm)
        make_zen(asm)
        n_combo = apply_combo_zh(asm)
        n_font_tip = apply_font_tips(asm)
        apply_tip_timing(asm)
        apply_title(asm)

    print('词表 %d 条，命中 ldstr %d 处，覆盖 %d 条'
          % (len(TERMS), sum(hits.values()), len(hits)))
    if skipped:
        print('身份保护跳过 %d 条：' % len(skipped))
        for s in sorted(skipped):
            print('    %-24r <- %s' % (s, skipped[s]))
    if n_font:
        print('界面字体：%d 处换成 %s' % (n_font, FONT_TO))
    if n_font_tip:
        print('字体按钮静态提示：%d 个' % n_font_tip)
    if any(n_combo):
        print('下拉框：枚举项中文 %d 处、回读翻回英文 %d 处、画廊项中文 %d 处' % n_combo)
    if n_hint_text or n_hint_add or n_hint_anim:
        print('悬浮提示：%d 处 set_Text 挂中文（%d 种控件助手）、%d 个菜单/画廊项挂中文、'
              '%d 个转场名直接中文化' % (n_hint_text, n_hint_fn, n_hint_add, n_hint_anim))
    miss = [k for k in TERMS if k not in hits]
    if miss:
        print('未命中（没有这个字面量，或落点全是身份）：')
        for k in miss:
            print('   ', repr(k))

    if a.dry_run:
        print('\n[dry-run] 未写入')
        return 0

    import shutil, time
    if os.path.exists(DST):
        bak = DST + '.ilprev-' + time.strftime('%m%d-%H%M%S')
        shutil.copy2(DST, bak)
    asm.Write(DST)
    print('已写入 →', DST)
    print('大小 %d → %d 字节' % (os.path.getsize(SRC), os.path.getsize(DST)))
    return 0


if __name__ == '__main__':
    sys.exit(main())
