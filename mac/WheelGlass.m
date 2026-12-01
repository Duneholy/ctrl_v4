#import <AppKit/AppKit.h>
#import <math.h>
#import <CoreServices/CoreServices.h>

// Electron supplies its content NSView on the main thread. Keep the web
// content above the glass so its transparent canvas still handles input.
int updateWheelGlass(void *handle, int count, double frost, double centerY) {
    if (@available(macOS 26.0, *)) {
        NSView *host = (__bridge NSView *)handle;
        static __weak NSView *previousHost;
        static NSView *layer;
        if (!host) return 0;
        if (previousHost != host) {
            [layer removeFromSuperview];
            layer = [[NSView alloc] initWithFrame:host.bounds];
            layer.autoresizingMask = NSViewWidthSizable | NSViewHeightSizable;
            [host addSubview:layer positioned:NSWindowBelow relativeTo:nil];
            previousHost = host;
        }
        // A glass view samples its own window. Give it a live desktop
        // backdrop even at minimum frost so the lens can bend background detail.
        if (layer.subviews.count != count + 1) {
            for (NSView *view in [layer.subviews copy]) [view removeFromSuperview];
            for (int i = 0; i <= count; i++) {
                BOOL center = i == count;
                double angle = -M_PI_2 + i * 2 * M_PI / MAX(count, 1);
                CGFloat x = center ? 210 : 210 + 92 * cos(angle);
                CGFloat y = center ? centerY : centerY + 92 * sin(angle);
                NSSize size = center ? NSMakeSize(86, 28) : NSMakeSize(92, 92);
                CGFloat radius = size.height / 2;
                NSRect frame = NSMakeRect(x - size.width / 2,
                    NSHeight(layer.bounds) - y - radius, size.width, size.height);
                NSView *section = [[NSView alloc] initWithFrame:frame];
                NSVisualEffectView *backdrop = [[NSVisualEffectView alloc] initWithFrame:section.bounds];
                backdrop.blendingMode = NSVisualEffectBlendingModeBehindWindow;
                backdrop.material = NSVisualEffectMaterialUnderWindowBackground;
                backdrop.state = NSVisualEffectStateActive;
                backdrop.maskImage = [NSImage imageWithSize:size flipped:NO drawingHandler:^BOOL(NSRect rect) {
                    [NSColor.blackColor setFill];
                    [[NSBezierPath bezierPathWithRoundedRect:rect xRadius:radius yRadius:radius] fill];
                    return YES;
                }];
                [section addSubview:backdrop];
                NSGlassEffectView *glass = [[NSGlassEffectView alloc] initWithFrame:section.bounds];
                glass.cornerRadius = radius;
                glass.style = NSGlassEffectViewStyleClear;
                [section addSubview:glass];
                [layer addSubview:section];
            }
        }
        NSUInteger index = 0;
        for (NSView *section in layer.subviews) {
            double angle = -M_PI_2 + index * 2 * M_PI / MAX(count, 1);
            CGFloat y = index == count ? centerY : centerY + 92 * sin(angle);
            [section setFrameOrigin:NSMakePoint(NSMinX(section.frame),
                NSHeight(layer.bounds) - y - NSHeight(section.frame) / 2)];
            index++;
            NSView *backdrop = section.subviews.firstObject;
            backdrop.hidden = frost <= 0;
            backdrop.alphaValue = frost;
            section.subviews.lastObject.alphaValue = 0.16 + 0.84 * frost;
        }
        return 1;
    }
    return 0;
}

// Items added manually in System Settings are stored in the user's login list.
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
int isManualLoginItem(void) {
    LSSharedFileListRef list = LSSharedFileListCreate(NULL, kLSSharedFileListSessionLoginItems, NULL);
    if (!list) return 0;
    NSArray *items = CFBridgingRelease(LSSharedFileListCopySnapshot(list, NULL));
    CFRelease(list);
    NSURL *bundle = NSBundle.mainBundle.bundleURL.URLByResolvingSymlinksInPath;
    for (id entry in items) {
        NSURL *url = CFBridgingRelease(LSSharedFileListItemCopyResolvedURL(
            (__bridge LSSharedFileListItemRef)entry,
            kLSSharedFileListNoUserInteraction | kLSSharedFileListDoNotMountVolumes, NULL));
        if ([url.URLByResolvingSymlinksInPath.path isEqualToString:bundle.path]) return 1;
    }
    return 0;
}
#pragma clang diagnostic pop
