// One X11 child inside Settings, never a second Wayland title-bar surface.
#include <xcb/xcb.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

static xcb_connection_t *c;
static xcb_window_t root, dialog, button;
static xcb_atom_t title, protocols, wm_delete;
static xcb_gcontext_t gc;
static int side, hovered, pressed;

static xcb_atom_t atom(const char *name) {
    xcb_intern_atom_reply_t *r = xcb_intern_atom_reply(c,
        xcb_intern_atom(c, 0, strlen(name), name), NULL);
    if (!r) exit(2);
    xcb_atom_t a = r->atom;
    free(r);
    return a;
}

static int matches(xcb_window_t w, xcb_atom_t property, const char *s, int n) {
    xcb_get_property_reply_t *r = xcb_get_property_reply(c,
        xcb_get_property(c, 0, w, property, XCB_ATOM_ANY, 0, 64), NULL);
    int ok = r && r->format == 8 && !r->bytes_after &&
        xcb_get_property_value_length(r) == n &&
        !memcmp(xcb_get_property_value(r), s, n);
    free(r);
    return ok;
}

static int settings(xcb_window_t w) {
    const char cls[] = "baidunetdisk\0baidunetdisk";
    return matches(w, title, "设置", sizeof("设置")-1) &&
           matches(w, XCB_ATOM_WM_CLASS, cls, sizeof(cls));
}

static void paint(void) {
    uint32_t bg = hovered ? (pressed ? 0xffb91c2e : 0xffc42b1c) : 0xfff3f5f9;
    uint32_t fg = hovered ? 0xffffffff : 0xff343b48;
    xcb_rectangle_t box = {0, 0, side, side};
    xcb_change_gc(c, gc, XCB_GC_FOREGROUND, &bg);
    xcb_poly_fill_rectangle(c, button, gc, 1, &box);
    xcb_change_gc(c, gc, XCB_GC_FOREGROUND, &fg);
    int a = side*3/10, b = side-1-a;
    xcb_segment_t cross[] = {{a,a,b,b}, {a,b,b,a}};
    xcb_poly_segment(c, button, gc, 2, cross);
}

static void detach(void) {
    if (!button) return;
    xcb_free_gc(c, gc);
    xcb_destroy_window(c, button);
    button = dialog = gc = XCB_NONE;
    hovered = pressed = 0;
}

static void inspect(xcb_window_t w) {
    if (w == root || w == button || (dialog && dialog != w)) return;
    if (!settings(w)) {
        if (w == dialog) detach();
        return;
    }
    if (button) return;
    xcb_get_geometry_reply_t *g = xcb_get_geometry_reply(c, xcb_get_geometry(c,w), NULL);
    if (!g) return;
    side = (g->width*30+362)/724;
    if (side < 24) side = 24;
    if (side > 96) side = 96;
    uint32_t values[] = {0xfff3f5f9, XCB_GRAVITY_NORTH_EAST, 1,
        XCB_EVENT_MASK_EXPOSURE | XCB_EVENT_MASK_ENTER_WINDOW | XCB_EVENT_MASK_LEAVE_WINDOW |
        XCB_EVENT_MASK_BUTTON_PRESS | XCB_EVENT_MASK_BUTTON_RELEASE};
    dialog = w;
    button = xcb_generate_id(c);
    xcb_create_window(c, XCB_COPY_FROM_PARENT, button, w, g->width-side-4, 4, side, side,
        0, XCB_WINDOW_CLASS_INPUT_OUTPUT, XCB_COPY_FROM_PARENT,
        XCB_CW_BACK_PIXEL | XCB_CW_WIN_GRAVITY | XCB_CW_OVERRIDE_REDIRECT | XCB_CW_EVENT_MASK, values);
    free(g);
    gc = xcb_generate_id(c);
    uint32_t width = (side+9)/15;
    xcb_create_gc(c, gc, button, XCB_GC_LINE_WIDTH, &width);
    xcb_map_window(c, button);
    paint();
}

static void watch(xcb_window_t w) {
    uint32_t mask = XCB_EVENT_MASK_PROPERTY_CHANGE;
    xcb_change_window_attributes(c, w, XCB_CW_EVENT_MASK, &mask);
    inspect(w);
}

int main(void) {
    c = xcb_connect(NULL,NULL);
    if (xcb_connection_has_error(c)) return 1;
    root = xcb_setup_roots_iterator(xcb_get_setup(c)).data->root;
    title = atom("_NET_WM_NAME");
    protocols = atom("WM_PROTOCOLS");
    wm_delete = atom("WM_DELETE_WINDOW");
    uint32_t mask = XCB_EVENT_MASK_SUBSTRUCTURE_NOTIFY;
    xcb_change_window_attributes(c, root, XCB_CW_EVENT_MASK, &mask);
    xcb_query_tree_reply_t *tree = xcb_query_tree_reply(c,xcb_query_tree(c,root),NULL);
    if (!tree) return 2;
    for (int i=0;i<tree->children_len;i++) watch(xcb_query_tree_children(tree)[i]);
    free(tree);
    xcb_generic_event_t *ev;
    while (xcb_flush(c)>0 && (ev=xcb_wait_for_event(c))) {
        unsigned type = ev->response_type & 127;
        switch(type) {
        case XCB_MAP_NOTIFY: watch(((xcb_map_notify_event_t*)ev)->window); break;
        case XCB_UNMAP_NOTIFY:
            if (((xcb_unmap_notify_event_t*)ev)->window == dialog) detach();
            break;
        case XCB_DESTROY_NOTIFY:
            if (((xcb_destroy_notify_event_t*)ev)->window == dialog) detach();
            break;
        case XCB_PROPERTY_NOTIFY: {
            xcb_property_notify_event_t *e = (void*)ev;
            if (e->atom == title || e->atom == XCB_ATOM_WM_CLASS) inspect(e->window);
            break;
        }
        case XCB_EXPOSE: if (button) paint(); break;
        case XCB_ENTER_NOTIFY: case XCB_LEAVE_NOTIFY:
            hovered = type==XCB_ENTER_NOTIFY;
            if (button) paint();
            break;
        case XCB_BUTTON_PRESS: case XCB_BUTTON_RELEASE: {
            xcb_button_press_event_t *e = (void*)ev;
            if (!button || e->event!=button || e->detail!=1) break;
            if (pressed && type==XCB_BUTTON_RELEASE && e->event_x>=0 && e->event_x<side &&
                e->event_y>=0 && e->event_y<side && settings(dialog)) {
                xcb_client_message_event_t close = {.response_type=XCB_CLIENT_MESSAGE,
                    .format=32, .window=dialog, .type=protocols, .data.data32={wm_delete,e->time}};
                xcb_send_event(c,0,dialog,XCB_EVENT_MASK_NO_EVENT,(const char*)&close);
            }
            pressed = type==XCB_BUTTON_PRESS;
            paint();
            break;
        }
        }
        free(ev);
    }
    xcb_disconnect(c);
    return 0;
}
