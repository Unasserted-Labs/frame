#pragma once
#import <UserNotifications/UserNotifications.h>

// UserNotifications requires the identity of an installed application. A
// runtime-hosted dll or command-line sample must not send as another app.
static BOOL frHasNotificationIdentity(void) {
    NSBundle *bundle = NSBundle.mainBundle;
    return bundle.bundleIdentifier.length && [bundle.bundleURL.pathExtension isEqualToString:@"app"];
}

static BOOL frNotify(NSString *title, NSString *message) {
    if (!frHasNotificationIdentity() || !title.length || !message.length) return NO;
    UNUserNotificationCenter *center = UNUserNotificationCenter.currentNotificationCenter;
    // Ask on first explicit use, never while creating the tray or launching.
    [center requestAuthorizationWithOptions:UNAuthorizationOptionAlert
        completionHandler:^(BOOL granted, NSError *error) {
            if (!granted || error) return;
            UNMutableNotificationContent *content = [UNMutableNotificationContent new];
            content.title = title;
            content.body = message;
            UNNotificationRequest *request = [UNNotificationRequest
                requestWithIdentifier:NSUUID.UUID.UUIDString content:content trigger:nil];
            [center addNotificationRequest:request withCompletionHandler:nil];
        }];
    return YES; // Submitted, not a promise of delivery.
}
