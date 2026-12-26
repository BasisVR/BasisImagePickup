using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Basis.ImagePickup.Tests
{
    public class BasisImagePickupRouteTests
    {
        private Dictionary<ushort, object> links;
        private Func<ushort, object> linkOf;
        private BasisImagePickupRoute route;

        [SetUp]
        public void SetUp()
        {
            links = new Dictionary<ushort, object>();
            linkOf = id => links.TryGetValue(id, out object link) ? link : null;
            route = new BasisImagePickupRoute();
        }

        [Test]
        public void EachRecipientStartsOnTheLinkItHas()
        {
            links[2] = new object();
            route.Refresh(new ushort[] { 1, 2, 3 }, linkOf);
            Assert.That(route.Direct, Is.EqualTo(new ushort[] { 2 }));
            Assert.That(route.Relayed, Is.EqualTo(new ushort[] { 1, 3 }));
        }

        [Test]
        public void ATransferThatStartedOnTheRelayStaysThereWhenALinkComesUp()
        {
            ushort[] recipients = { 1, 2 };
            route.Refresh(recipients, linkOf);
            links[2] = new object();
            route.Refresh(recipients, linkOf);
            Assert.That(route.Direct, Is.Empty);
            Assert.That(route.Relayed, Is.EqualTo(recipients));

            BasisImagePickupRoute next = new BasisImagePickupRoute();
            next.Refresh(recipients, linkOf);
            Assert.That(next.Direct, Is.EqualTo(new ushort[] { 2 }), "the next transfer takes the link");
        }

        [Test]
        public void ALinkThatEndedOrWasReplacedLeavesTheTransferOnTheRelay()
        {
            ushort[] recipients = { 1, 2 };
            links[1] = new object();
            links[2] = new object();
            route.Refresh(recipients, linkOf);
            links.Remove(1);
            links[2] = new object();
            route.Refresh(recipients, linkOf);
            links[1] = new object();
            route.Refresh(recipients, linkOf);
            Assert.That(route.Direct, Is.Empty);
            Assert.That(route.Relayed, Is.EqualTo(recipients));
        }

        [Test]
        public void ARecipientWhoLeftIsDroppedAndAnUnchangedCohortKeepsItsArrays()
        {
            links[2] = new object();
            ushort[] recipients = { 1, 2, 3 };
            route.Refresh(recipients, linkOf);
            ushort[] direct = route.Direct, relayed = route.Relayed;
            route.Refresh(recipients, linkOf);
            Assert.That(route.Direct, Is.SameAs(direct));
            Assert.That(route.Relayed, Is.SameAs(relayed));
            route.Refresh(new ushort[] { 2, 3 }, linkOf);
            Assert.That(route.Direct, Is.EqualTo(new ushort[] { 2 }));
            Assert.That(route.Relayed, Is.EqualTo(new ushort[] { 3 }));
        }
    }
}
