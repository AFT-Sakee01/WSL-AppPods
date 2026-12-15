# SPDX-License-Identifier: MPL-2.0
# Changes to Supreeeme/xwayland-satellite v0.8.3 (see display/LICENSE).
from pathlib import Path
s=Path('original.rs').read_text()
def sub(a,b,n=1):
 global s
 assert s.count(a)==n,a
 s=s.replace(a,b)
sub('    x_data: DecorationsBox,','    x_data: DecorationsBox,\n    min_data: DecorationsBox,')
sub('                x_data: DecorationsBox::default(),','                x_data: DecorationsBox::default(),\n                min_data: DecorationsBox::default(),')
sub('let x = x_pixmap(drawn_height as u32, self.scale, self.x_data.hovered);','''let x = controls(drawn_height as u32, self.scale, self.x_data.hovered, self.min_data.hovered);''')
sub('let x = x_pixmap(self.pixmap.height(), self.scale, self.x_data.hovered);','let x = controls(self.pixmap.height(), self.scale, self.x_data.hovered, self.min_data.hovered);')
sub('        self.pixmap = bar;', '''        // The viewport uses logical coordinates. Match both hit regions to the rendered
        // control strip, including when the compositor scales a very narrow surface.
        let button = width as f32 * x.height() as f32 / bar.width() as f32;
        let right = width as f32;
        let h = Self::TITLEBAR_HEIGHT as f32;
        self.x_data.rect = Rect::from_ltrb(right-button, 0., right, h).unwrap();
        self.min_data.rect = Rect::from_ltrb(right-2.*button, 0., right-button, h).unwrap();
        self.pixmap = bar;''')
sub('self.pixmap.width() - self.x_data.rect.width() as u32,','self.pixmap.width().saturating_sub(2*self.pixmap.height()),')
sub('if self.x_data.check_hovered(x as f32, y as f32) {','''let close_changed = self.x_data.check_hovered(x as f32, y as f32);
        let min_changed = self.min_data.check_hovered(x as f32, y as f32);
        if close_changed || min_changed {''')
sub('if self.x_data.hovered {\n            self.x_data.hovered = false;', '''if self.x_data.hovered || self.min_data.hovered {
            self.x_data.hovered = false;
            self.min_data.hovered = false;''')
sub('            true\n        } else {\n            toplevel._move','''            true
        } else if self.min_data.hovered {
            // xdg_toplevel maps this request to a normal Windows taskbar minimize.
            // Keep both the X client and the private display alive for restore.
            toplevel.set_minimized();
            false
        } else {
            toplevel._move''')
sub('fn x_pixmap(','''fn controls(height: u32, scale: f32, close: bool, minimize: bool) -> Pixmap {
    let mut strip = Pixmap::new(height*2, height).unwrap();
    strip.fill(if minimize { Color::from_rgba8(229, 232, 237, 255) } else { Color::WHITE });
    let size = height as f32;
    let stroke = scale.max(1.).round();
    let dash = Rect::from_xywh((size*0.30).round(), ((size-stroke)/2.).round(),
                               (size*0.40).round().max(1.), stroke).unwrap();
    let mut paint = Paint::default();
    paint.set_color(Color::from_rgba8(26, 28, 31, 255));
    strip.fill_rect(dash,&paint,Transform::identity(),None);
    let x = x_pixmap(height,scale,close);
    strip.draw_pixmap(height as i32,0,x.as_ref(),&Default::default(),Transform::identity(),None);
    strip
}

fn x_pixmap(''')
a=s.index("        self.x_data = DecorationsBox {")
b=s.index("        // The viewport",a)
s=s[:a]+s[b:]
sub("self.rect.left()..=self.rect.right()", "self.rect.left()..self.rect.right()")

# Make title bar repaints independent of frames in a static X11 client. Set
# subsurface position once, keep the parent in control of geometry and lifetime.
sub("        subsurface.set_position(0, -Self::TITLEBAR_HEIGHT);",'''        subsurface.set_position(0, -Self::TITLEBAR_HEIGHT);
        // A synchronized subsurface waits for the parent to commit. An idle X11
        // client may never do that after a pointer enters/leaves the controls.
        subsurface.set_desync();''')
sub("        self.viewport.set_destination(width, Self::TITLEBAR_HEIGHT);",'''        self.viewport.set_destination(width, Self::TITLEBAR_HEIGHT);
        self.surface.damage_buffer(0, 0, drawn_width, drawn_height);''')
sub("Color::from_rgba8(229, 232, 237, 255)", "Color::from_rgba8(196, 227, 255, 255)")
sub("paint.set_color(Color::from_rgba8(26, 28, 31, 255));",'''paint.set_color(if minimize {
        Color::from_rgba8(0, 71, 138, 255)
    } else {
        Color::from_rgba8(26, 28, 31, 255)
    });''')
sub("x.fill(Color::from_rgba(1.0, 0.0, 0.0, 0.8).unwrap());", "x.fill(Color::from_rgba8(196, 43, 28, 255));")
sub('''    x.stroke_path(
        &line,
        &Default::default(),''','''    let mut glyph = Paint::default();
    glyph.set_color(if hovered { Color::WHITE } else { Color::from_rgba8(26, 28, 31, 255) });
    x.stroke_path(
        &line,
        &glyph,''')
sub('redraw_x_pixmap', 'redraw_controls', 3)
sub('''        self.surface
            .damage_buffer(0, 0, damaged_width as i32, last_title_rect.height() as i32);''','''        self.surface
            .damage_buffer(0, 0, damaged_width as i32, self.pixmap.height() as i32);''')
Path('decoration.rs').write_text(s)
