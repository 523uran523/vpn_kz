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

static jstring result(JNIEnv *env, char *value) {
    if (!value) return (*env)->NewStringUTF(env, "");
    jstring out = (*env)->NewStringUTF(env, value);
    free(value);
    return out;
}
JNIEXPORT jstring JNICALL Java_local_kzvk_android_NativeBridge_validateProfile(JNIEnv *env, jclass cls, jstring input) {
    if (!input) return (*env)->NewStringUTF(env,"invalid_profile");
    const char *raw=(*env)->GetStringUTFChars(env,input,0);
    if (!raw) return NULL;
    char *out=kzValidate((char *)raw);
    (*env)->ReleaseStringUTFChars(env,input,raw);
    return result(env,out);
}
JNIEXPORT jstring JNICALL Java_local_kzvk_android_NativeBridge_validateKZ(JNIEnv *env, jclass cls, jstring input) {
    if (!input) return (*env)->NewStringUTF(env,"invalid_profile");
    const char *raw=(*env)->GetStringUTFChars(env,input,0);
    if (!raw) return NULL;
    char *out=kzValidateKZ((char *)raw);
    (*env)->ReleaseStringUTFChars(env,input,raw);
    return result(env,out);
}
JNIEXPORT jstring JNICALL Java_local_kzvk_android_NativeBridge_generateKeys(JNIEnv *env,jclass cls) { return result(env,kzGenerate()); }
JNIEXPORT jint JNICALL Java_local_kzvk_android_NativeBridge_start(JNIEnv *env,jclass cls,jint fd,jstring input,jstring mode) {
    if (!input) { close(fd); return 1; }
    const char *raw=(*env)->GetStringUTFChars(env,input,0);
    if (!raw) { close(fd); return 1; }
    const char *md = mode ? (*env)->GetStringUTFChars(env,mode,0) : 0;
    int out=kzStart(fd,(char *)raw, md ? (char *)md : (char *)"VK");
    (*env)->ReleaseStringUTFChars(env,input,raw);
    if (md) (*env)->ReleaseStringUTFChars(env,mode,md);
    return out;
}
JNIEXPORT void JNICALL Java_local_kzvk_android_NativeBridge_stop(JNIEnv *env,jclass cls) { kzStop(); }
JNIEXPORT jstring JNICALL Java_local_kzvk_android_NativeBridge_status(JNIEnv *env,jclass cls) { return result(env,kzStatus()); }
JNIEXPORT void JNICALL Java_local_kzvk_android_NativeBridge_pathChanged(JNIEnv *env,jclass cls) { kzPathChanged(); }
