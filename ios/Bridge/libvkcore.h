#ifndef LIBVKCORE_H
#define LIBVKCORE_H

#include <stdint.h>

typedef void (*kz_packet_writer_fn)(const void *data, int32_t len, int32_t family);

char *KZGenerate(void);
int KZValidate(const char *raw);
int KZValidateKZ(const char *raw);
int32_t KZFindUtunFd(void);
void KZSetPacketWriter(kz_packet_writer_fn fn);
void KZPushPacket(const void *data, int32_t length);
int KZStartIos(const char *raw, const char *mode);
int KZStartIosWithFd(int32_t fd, const char *raw, const char *mode);
void KZStop(void);
char *KZStatus(void);
void KZPathChanged(void);
void KZFree(char *p);

#endif
