import base64
import copy
import importlib.util
from pathlib import Path
import unittest

spec=importlib.util.spec_from_file_location('enroll',Path(__file__).with_name('Server-Enroll-Phone.py'))
enroll=importlib.util.module_from_spec(spec)
spec.loader.exec_module(enroll)


class PeerChecks(unittest.TestCase):
    def setUp(self):
        self.owner=base64.b64encode(bytes([7])*32).decode()
        self.phone=base64.b64encode(bytes([9])*32).decode()
        self.request={'public_key':self.phone,'proposed_allowed_ips':['10.77.77.3/32']}
        self.config={'log':{'disabled':True},'endpoints':[{'type':'wireguard','system':False,
            'address':['10.77.77.1/32'],'listen_port':51888,'private_key':'synthetic-only',
            'peers':[{'public_key':self.owner,'allowed_ips':['10.77.77.2/32']}]}],
            'outbounds':[{'type':'direct'}],'route':{'final':'internet','rules':[{'action':'reject','ip_is_private':True}]}}

    def test_add_preserves_all_previous_configuration(self):
        original=copy.deepcopy(self.config)
        new,changed=enroll.make_candidate(self.config,self.request)
        self.assertTrue(changed)
        self.assertEqual(original,self.config)
        self.assertEqual(new['endpoints'][0]['peers'][:-1],original['endpoints'][0]['peers'])
        new['endpoints'][0]['peers'].pop()
        self.assertEqual(new,original)

    def test_idempotent_same_peer(self):
        new,_=enroll.make_candidate(self.config,self.request)
        again,changed=enroll.make_candidate(new,self.request)
        self.assertFalse(changed)
        self.assertEqual(new,again)

    def test_refuse_address_conflict(self):
        for address in ('10.77.77.3/32','10.77.77.0/24'):
            cfg=copy.deepcopy(self.config)
            cfg['endpoints'][0]['peers'].append({'public_key':self.owner,'allowed_ips':[address]})
            with self.assertRaises(RuntimeError):enroll.make_candidate(cfg,self.request)

    def test_refuse_overwriting_owner(self):
        req=dict(self.request,public_key=self.owner)
        with self.assertRaises(RuntimeError):enroll.make_candidate(self.config,req)

    def test_refuse_endpoint_changes(self):
        for field,value in (('system',True),('listen_port',443),('address',['10.77.77.9/32'])):
            cfg=copy.deepcopy(self.config);cfg['endpoints'][0][field]=value
            with self.assertRaises(RuntimeError):enroll.make_candidate(cfg,self.request)

    def test_refuse_key_or_ip_change(self):
        for req in (dict(self.request,public_key='invalid'),dict(self.request,proposed_allowed_ips=['10.77.77.2/32'])):
            with self.assertRaises((ValueError,RuntimeError)):enroll.make_candidate(self.config,req)


if __name__=='__main__':unittest.main()
