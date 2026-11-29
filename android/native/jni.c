// SPDX-License-Identifier: GPL-3.0-or-later
#include <jni.h>
#include <stdlib.h>
#include <unistd.h>

extern char *kzValidate(char *);
extern char *kzValidateKZ(char *);
extern char *kzGenerate(void);
extern int kzStart(int, char *, char *);
extern void kzStop(void);
extern char *kzStatus(void);
extern void kzPathChanged(void);

static JavaVM *g_jvm = NULL;
static jclass g_bridge_cls = NULL;
static jmethodID g_protect_mid = NULL;

// JNI_OnLoad is provided by sing-box (common/jni/jni_android.c); defining it
// here as well makes the linker fail with "duplicate symbol: JNI_OnLoad".
// JavaVM and the bridge class are resolved lazily on the first JNI call.

static void ensure_protect_hook(JNIEnv *env, jclass cls) {
    if (g_jvm && g_bridge_cls && g_protect_mid) return;
    if (!g_jvm && env) (*env)->GetJavaVM(env, &g_jvm);
    if (!g_bridge_cls && env && cls) {
        g_bridge_cls = (jclass)(*env)->NewGlobalRef(env, cls);
    }
    if (env && g_bridge_cls && !g_protect_mid) {
        g_protect_mid = (*env)->GetStaticMethodID(env, g_bridge_cls, "protectFd", "(I)Z");
        if ((*env)->ExceptionCheck(env)) (*env)->ExceptionClear(env);
    }
}

int kzProtectFd(int fd) {
    if (fd < 0 || !g_jvm || !g_bridge_cls || !g_protect_mid) return 0;
    JNIEnv *env = NULL;
    int attached = 0;
    jint state = (*g_jvm)->GetEnv(g_jvm, (void **)&env, JNI_VERSION_1_6);
    if (state == JNI_EDETACHED) {
        if ((*g_jvm)->AttachCurrentThread(g_jvm, &env, NULL) != JNI_OK || !env) return 0;
        attached = 1;
    } else if (state != JNI_OK || !env) {
        return 0;
    }
    jboolean ok = (*env)->CallStaticBooleanMethod(env, g_bridge_cls, g_protect_mid, (jint)fd);
    if ((*env)->ExceptionCheck(env)) {
        (*env)->ExceptionClear(env);
        ok = JNI_FALSE;
    }
    if (attached) (*g_jvm)->DetachCurrentThread(g_jvm);
    return ok == JNI_TRUE ? 1 : 0;
}

static jstring result(JNIEnv *env, char *value) {
    if (!value) return (*env)->NewStringUTF(env, "");
    jstring out = (*env)->NewStringUTF(env, value);
    free(value);
    return out;
}
JNIEXPORT jstring JNICALL Java_local_kzvk_android_NativeBridge_validateProfile(JNIEnv *env, jclass cls, jstring input) {
    ensure_protect_hook(env, cls);
    if (!input) return (*env)->NewStringUTF(env,"invalid_profile");
    const char *raw=(*env)->GetStringUTFChars(env,input,0);
    if (!raw) return NULL;
    char *out=kzValidate((char *)raw);
    (*env)->ReleaseStringUTFChars(env,input,raw);
    return result(env,out);
}
JNIEXPORT jstring JNICALL Java_local_kzvk_android_NativeBridge_validateKZ(JNIEnv *env, jclass cls, jstring input) {
    ensure_protect_hook(env, cls);
    if (!input) return (*env)->NewStringUTF(env,"invalid_profile");
    const char *raw=(*env)->GetStringUTFChars(env,input,0);
    if (!raw) return NULL;
    char *out=kzValidateKZ((char *)raw);
    (*env)->ReleaseStringUTFChars(env,input,raw);
    return result(env,out);
}
JNIEXPORT jstring JNICALL Java_local_kzvk_android_NativeBridge_generateKeys(JNIEnv *env,jclass cls) {
    ensure_protect_hook(env, cls);
    return result(env,kzGenerate());
}
JNIEXPORT jint JNICALL Java_local_kzvk_android_NativeBridge_start(JNIEnv *env,jclass cls,jint fd,jstring input,jstring mode) {
    ensure_protect_hook(env, cls);
    if (!input) { close(fd); return 1; }
    const char *raw=(*env)->GetStringUTFChars(env,input,0);
    if (!raw) { close(fd); return 1; }
    const char *md = mode ? (*env)->GetStringUTFChars(env,mode,0) : 0;
    int out=kzStart(fd,(char *)raw, md ? (char *)md : (char *)"VK");
    (*env)->ReleaseStringUTFChars(env,input,raw);
    if (md) (*env)->ReleaseStringUTFChars(env,mode,md);
    return out;
}
JNIEXPORT void JNICALL Java_local_kzvk_android_NativeBridge_stop(JNIEnv *env,jclass cls) { (void)env; (void)cls; kzStop(); }
JNIEXPORT jstring JNICALL Java_local_kzvk_android_NativeBridge_status(JNIEnv *env,jclass cls) { (void)cls; return result(env,kzStatus()); }
JNIEXPORT void JNICALL Java_local_kzvk_android_NativeBridge_pathChanged(JNIEnv *env,jclass cls) { (void)env; (void)cls; kzPathChanged(); }
